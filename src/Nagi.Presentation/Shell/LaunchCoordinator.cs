using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using Nagi.Core.Library;
using Nagi.Core.Platform;
using Nagi.Core.Playback;
using Nagi.Core.Presence;
using Nagi.Core.Scrobbling;
using Nagi.Presentation.MusicServers;
using Nagi.Presentation.Player;
using Nagi.Presentation.Settings;
using Nagi.Presentation.Theme;

namespace Nagi.Presentation.Shell;

/// <summary>
///     Runs the app's launch: starts the services in the order they depend on each other, shows the main shell or
///     onboarding and then the windows the settings ask for, and stops the services when the main window closes. Files
///     and commands that this launch or a later one asks for wait until the services are up.
/// </summary>
public sealed class LaunchCoordinator
{
    private readonly ConcurrentQueue<string> _queuedFiles = new();
    private readonly IWindowService _windowService;
    private readonly WindowBehavior _windowBehavior;
    private readonly IApplicationLifecycle _applicationLifecycle;
    private readonly ILibraryReader _libraryReader;
    private readonly ILibraryFolderService _libraryFolderService;
    private readonly LibraryFolderWatcher _libraryFolderWatcher;
    private readonly IMusicPlaybackService _playbackService;
    private readonly IEqualizerService _equalizerService;
    private readonly ScrobbleCoordinator _scrobbleCoordinator;
    private readonly DiscordPresenceService _discordPresenceService;
    private readonly TrayIconViewModel _trayIconViewModel;
    private readonly PlayerViewModel _playerViewModel;
    private readonly SettingsViewModel _settingsViewModel;
    private readonly ThemeCoordinator _themeCoordinator;
    private readonly MusicServerPrompts _musicServerPrompts;
    private readonly IDispatcherService _dispatcherService;
    private readonly ILogger<LaunchCoordinator> _logger;
    private volatile bool _isActivatedExternally;
    private LaunchCommand _pendingCommand;
    private bool _isReady;
    private bool _isPlayingQueuedFiles;

    public LaunchCoordinator(IWindowService windowService, WindowBehavior windowBehavior,
        IApplicationLifecycle applicationLifecycle, ILibraryReader libraryReader,
        ILibraryFolderService libraryFolderService, LibraryFolderWatcher libraryFolderWatcher,
        IMusicPlaybackService playbackService, IEqualizerService equalizerService,
        ScrobbleCoordinator scrobbleCoordinator, DiscordPresenceService discordPresenceService,
        TrayIconViewModel trayIconViewModel, PlayerViewModel playerViewModel, SettingsViewModel settingsViewModel,
        ThemeCoordinator themeCoordinator, MusicServerPrompts musicServerPrompts, IDispatcherService dispatcherService,
        ILogger<LaunchCoordinator> logger)
    {
        _windowService = windowService;
        _windowBehavior = windowBehavior;
        _applicationLifecycle = applicationLifecycle;
        _libraryReader = libraryReader;
        _libraryFolderService = libraryFolderService;
        _libraryFolderWatcher = libraryFolderWatcher;
        _playbackService = playbackService;
        _equalizerService = equalizerService;
        _scrobbleCoordinator = scrobbleCoordinator;
        _discordPresenceService = discordPresenceService;
        _trayIconViewModel = trayIconViewModel;
        _playerViewModel = playerViewModel;
        _settingsViewModel = settingsViewModel;
        _themeCoordinator = themeCoordinator;
        _musicServerPrompts = musicServerPrompts;
        _dispatcherService = dispatcherService;
        _logger = logger;
    }

    /// <summary>
    ///     Plays <paramref name="filePath" /> and runs <paramref name="command" /> once the services are up, and shows
    ///     the main window unless the request keeps the mini player. Call it from any thread, for this launch's own
    ///     request before <see cref="StartAsync" /> and for every request another instance forwards.
    /// </summary>
    public void Activate(string? filePath, LaunchCommand command)
    {
        _isActivatedExternally = true;
        if (!string.IsNullOrEmpty(filePath)) _queuedFiles.Enqueue(filePath);
        if (command != LaunchCommand.None) _pendingCommand = command;

        _dispatcherService.TryEnqueue(() =>
        {
            if (!_isReady || _windowService.IsExiting) return;

            _ = PlayQueuedFilesAsync();
            try
            {
                // The mini player command replaces the main window, and a file opened while the mini player is up
                // plays there without disrupting it.
                var staysInMiniPlayer = command == LaunchCommand.MiniPlayer ||
                                        (!string.IsNullOrEmpty(filePath) && _windowService.IsMiniPlayerActive);
                if (!staysInMiniPlayer) _windowService.ShowAndActivate();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to show the window for an activation");
            }

            _ = RunPendingCommandAsync();
        });
    }

    /// <summary>
    ///     Call once on the UI thread, after this launch's own request went to <see cref="Activate" />.
    /// </summary>
    public async Task StartAsync(Task databaseReady)
    {
        _windowBehavior.ShowWhileLoading();

        // A launch that opens a file plays it instead of the last session.
        await StartServicesAsync(databaseReady, restoreSession: _queuedFiles.IsEmpty);
        if (_windowService.IsExiting) return;
        _isReady = true;

        await ShowMainContentAsync();
        if (_windowService.IsExiting) return;
        _themeCoordinator.Start();
        // Server syncs can show prompts, so they wait for the main content.
        _musicServerPrompts.Start();

        _ = PlayQueuedFilesAsync();
        _windowBehavior.ShowWhenLoaded(_isActivatedExternally);
        await RunPendingCommandAsync();
    }

    /// <summary>
    ///     Saves the playback session and finalizes listen history. The caller disposes the provider afterwards.
    /// </summary>
    public async Task StopAsync()
    {
        _logger.LogInformation("Shutting down services.");

        _playerViewModel.Cleanup();
        _trayIconViewModel.Cleanup();
        _discordPresenceService.Stop();

        try
        {
            await _playbackService.SavePlaybackStateAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unexpected error saving application state.");
        }

        // Finalize listen history before disposing the database service provider.
        await _playbackService.DisposeAsync();
    }

    private async Task StartServicesAsync(Task databaseReady, bool restoreSession)
    {
        _logger.LogDebug("Starting core services initialization.");

        // Start non-EF services while database migration is still running.
        _discordPresenceService.Start();
        _trayIconViewModel.Initialize();
        var equalizerTask = _equalizerService.InitializeAsync();

        // Playback and settings both need EF ready. Scrobbling queries ListenHistory, including columns
        // added by recent migrations, so start it only after database migration has completed.
        await databaseReady;
        _scrobbleCoordinator.Start();
        // Off this thread: each one's first query builds its plan before it first yields.
        _ = Task.Run(_libraryFolderWatcher.Start);
        _ = Task.Run(_libraryFolderService.RefreshOnStartupAsync);
        var playbackTask = _playbackService.InitializeAsync(restoreSession);
        var settingsTask = _settingsViewModel.LoadSettingsAsync();

        await Task.WhenAll(equalizerTask, playbackTask, settingsTask);

        _logger.LogInformation("Core services initialized successfully.");
    }

    /// <summary>
    ///     Shows the main shell when a library folder exists, or onboarding when there is none.
    /// </summary>
    private async Task ShowMainContentAsync()
    {
        _logger.LogInformation("Showing the main content.");
        var hasFolders = await _libraryReader.HasAnyFolderAsync();
        if (_windowService.IsExiting) return;

        if (hasFolders) _applicationLifecycle.ShowMainShell();
        else _applicationLifecycle.ShowOnboarding();
    }

    private async Task RunPendingCommandAsync()
    {
        if (!_isReady || _windowService.IsExiting) return;
        var command = Interlocked.Exchange(ref _pendingCommand, LaunchCommand.None);

        try
        {
            switch (command)
            {
                case LaunchCommand.MiniPlayer:
                    _windowService.ShowMinimized();
                    _windowService.ShowMiniPlayer();
                    break;
                case LaunchCommand.ShuffleAll:
                    await _playbackService.PlayScopeAsync(SongScope.Library, startShuffled: true);
                    break;
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to run launch command {LaunchCommand}", command);
        }
    }

    private async Task PlayQueuedFilesAsync()
    {
        if (_isPlayingQueuedFiles) return;

        _isPlayingQueuedFiles = true;
        try
        {
            while (!_windowService.IsExiting && _queuedFiles.TryDequeue(out var filePath))
            {
                try
                {
                    await _playbackService.PlayTransientFileAsync(filePath);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Failed to process file '{FilePath}'", filePath);
                }
            }
        }
        finally
        {
            _isPlayingQueuedFiles = false;
        }
    }
}
