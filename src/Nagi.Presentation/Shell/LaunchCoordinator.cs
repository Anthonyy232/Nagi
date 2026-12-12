using Nagi.Core.Scanning;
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
    private readonly ICredentialLockerService _credentials;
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
        ICredentialLockerService credentials, ILogger<LaunchCoordinator> logger)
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
        _credentials = credentials;
        _logger = logger;
    }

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

    public async Task StartAsync(Task databaseReady)
    {
        _windowBehavior.ShowWhileLoading();

        await StartServicesAsync(databaseReady, restoreSession: _queuedFiles.IsEmpty);
        if (_windowService.IsExiting) return;

        await ShowMainContentAsync();
        if (_windowService.IsExiting) return;
        _themeCoordinator.Start();
        _musicServerPrompts.Start();

        _ = PlayQueuedFilesAsync();
        _windowBehavior.ShowWhenLoaded(_isActivatedExternally);
        _isReady = true;
        await RunPendingCommandAsync();
    }

    public async Task StopAsync()
    {
        _logger.LogInformation("Shutting down services.");

        _playerViewModel.Dispose();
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

        await _playbackService.DisposeAsync();
    }

    private async Task StartServicesAsync(Task databaseReady, bool restoreSession)
    {
        _logger.LogDebug("Starting core services initialization.");

        _discordPresenceService.Start();
        _trayIconViewModel.Initialize();
        var equalizerTask = _equalizerService.InitializeAsync();

        await databaseReady;
        _credentials.RemoveLastFmSessionFromEarlierVersions();
        _scrobbleCoordinator.Start();
        _ = Task.Run(_libraryFolderWatcher.Start);
        _ = Task.Run(_libraryFolderService.RefreshOnStartupAsync);
        var playbackTask = _playbackService.InitializeAsync(restoreSession);
        var settingsTask = _settingsViewModel.LoadSettingsAsync();

        await Task.WhenAll(equalizerTask, playbackTask, settingsTask);

        _logger.LogInformation("Core services initialized successfully.");
    }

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
