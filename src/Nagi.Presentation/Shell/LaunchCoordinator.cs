using Microsoft.Extensions.Logging;
using Nagi.Core.Library;
using Nagi.Core.Playback;
using Nagi.Core.Presence;
using Nagi.Core.Scanning;
using Nagi.Core.Scrobbling;
using Nagi.Presentation.MusicServers;
using Nagi.Presentation.Theme;

namespace Nagi.Presentation.Shell;

public sealed class LaunchCoordinator
{
    private readonly Queue<Activation> _activations = new();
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
    private readonly ThemeCoordinator _themeCoordinator;
    private readonly MusicServerPrompts _musicServerPrompts;
    private readonly ILogger<LaunchCoordinator> _logger;
    private Task _initialization = Task.CompletedTask;
    private Task _watcherStart = Task.CompletedTask;
    private Task _pendingPlayback = Task.CompletedTask;
    private LaunchState _state;

    private enum LaunchState
    {
        Starting,
        Ready,
        Stopping
    }

    private readonly record struct Activation(string? FilePath, LaunchCommand Command)
    {
        public bool IsFileOnly => FilePath is not null && Command == LaunchCommand.None;
    }

    public LaunchCoordinator(IWindowService windowService, WindowBehavior windowBehavior,
        IApplicationLifecycle applicationLifecycle, ILibraryReader libraryReader,
        ILibraryFolderService libraryFolderService, LibraryFolderWatcher libraryFolderWatcher,
        IMusicPlaybackService playbackService, IEqualizerService equalizerService,
        ScrobbleCoordinator scrobbleCoordinator, DiscordPresenceService discordPresenceService,
        TrayIconViewModel trayIconViewModel, ThemeCoordinator themeCoordinator,
        MusicServerPrompts musicServerPrompts, ILogger<LaunchCoordinator> logger)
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
        _themeCoordinator = themeCoordinator;
        _musicServerPrompts = musicServerPrompts;
        _logger = logger;
    }

    public bool IsStopping => _state == LaunchState.Stopping || _windowService.IsExiting;

    // Like startup and shutdown, forwarded activations run on the UI thread.
    public void Activate(string? filePath, LaunchCommand command)
    {
        if (IsStopping) return;
        var activation = new Activation(string.IsNullOrEmpty(filePath) ? null : filePath, command);
        _activations.Enqueue(activation);
        if (_state != LaunchState.Ready) return;

        var startProcessing = _activations.Count == 1;
        ShowWindow(activation);
        if (startProcessing) _pendingPlayback = ProcessPlaybackAsync();
    }

    public async Task StartAsync(Task databaseReady)
    {
        _windowBehavior.ShowWhileLoading();

        _discordPresenceService.Start();
        _trayIconViewModel.Initialize();
        var equalizerTask = _equalizerService.InitializeAsync();
        var hasFolders = StartLibraryAsync(databaseReady);
        _initialization = Task.WhenAll(equalizerTask, hasFolders);
        await _initialization;
        if (IsStopping) return;

        _logger.LogInformation("Showing the main content.");
        if (await hasFolders) _applicationLifecycle.ShowMainShell();
        else _applicationLifecycle.ShowOnboarding();

        if (IsStopping) return;
        _themeCoordinator.Start();
        _musicServerPrompts.Start();

        _windowBehavior.ShowWhenLoaded(_activations.Count > 0);
        var windowRequest = _activations.LastOrDefault(a => !a.IsFileOnly);
        if (windowRequest.Command == LaunchCommand.MiniPlayer) ShowWindow(windowRequest);
        if (IsStopping) return;

        _state = LaunchState.Ready;
        _pendingPlayback = ProcessPlaybackAsync();
    }

    private async Task<bool> StartLibraryAsync(Task databaseReady)
    {
        await databaseReady;
        if (IsStopping) return false;

        var hasFolders = Task.Run(() => _libraryReader.HasAnyFolderAsync());
        _scrobbleCoordinator.Start();
        _watcherStart = Task.Run(_libraryFolderWatcher.Start);
        _ = Task.Run(_libraryFolderService.RefreshOnStartupAsync);
        var restoreSession = !_activations.Any(activation => activation.FilePath is not null);
        var playback = _playbackService.InitializeAsync(restoreSession);
        await Task.WhenAll(playback, hasFolders);
        return await hasFolders;
    }

    public async Task StopAsync()
    {
        var saveSession = _state == LaunchState.Ready;
        _state = LaunchState.Stopping;
        _logger.LogInformation("Shutting down services.");
        _trayIconViewModel.Cleanup();

        try
        {
            if (saveSession) await _playbackService.SavePlaybackStateAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unexpected error saving application state.");
        }

        // Finalize the current listen while the database context factory is still available.
        await Task.WhenAll(_playbackService.DisposeAsync().AsTask(), _initialization, _watcherStart, _pendingPlayback);
    }

    private void ShowWindow(Activation activation)
    {
        if (IsStopping) return;
        try
        {
            if (activation.Command == LaunchCommand.MiniPlayer)
            {
                _windowService.ShowMinimized();
                _windowService.ShowMiniPlayer();
            }
            else if (!activation.IsFileOnly || !_windowService.IsMiniPlayerActive)
                _windowService.ShowAndActivate();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to show the window for an activation");
        }
    }

    private async Task ProcessPlaybackAsync()
    {
        while (!IsStopping && _activations.TryPeek(out var activation))
        {
            var (filePath, command) = activation;
            try
            {
                if (filePath is not null) await _playbackService.PlayTransientFileAsync(filePath);
                if (!IsStopping && command == LaunchCommand.ShuffleAll)
                    await _playbackService.PlayScopeAsync(SongScope.Library, startShuffled: true);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to process activation {LaunchCommand} for '{FilePath}'", command, filePath);
            }
            _activations.Dequeue();
        }
    }
}
