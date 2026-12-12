using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Nagi.Core.Artwork;
using Nagi.Core.Backup;
using Nagi.Core.Library;
using Nagi.Core.Lyrics.Romanization;
using Nagi.Core.Model;
using Nagi.Core.MusicServers;
using Nagi.Core.Platform;
using Nagi.Core.Playback;
using Nagi.Core.Playlists;
using Nagi.Core.Presence;
using Nagi.Core.Scanning;
using Nagi.Core.Scrobbling;
using Nagi.Core.Settings;
using Nagi.Presentation.Common;
using Nagi.Presentation.MusicServers;
using Nagi.Presentation.Navigation;
using Nagi.Presentation.Player;
using Nagi.Presentation.Settings;
using Nagi.Presentation.Shell;
using Nagi.Presentation.Tests.Utils;
using Nagi.Presentation.Theme;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Xunit;

namespace Nagi.Presentation.Tests.Shell;

public class LaunchCoordinatorTests : IDisposable
{
    private readonly SettingsService _settings = TestSettings.Create();
    private readonly ImmediateDispatcher _dispatcher = new();
    private readonly FakeTimeProvider _time = new();
    private readonly LibraryFakes _library = new();
    private readonly IWindowService _window = Substitute.For<IWindowService>();
    private readonly IApplicationLifecycle _lifecycle = Substitute.For<IApplicationLifecycle>();
    private readonly IMusicPlaybackService _playback = Substitute.For<IMusicPlaybackService>();
    private readonly IEqualizerService _equalizer = Substitute.For<IEqualizerService>();
    private readonly IAutoLaunchService _autoLaunch = Substitute.For<IAutoLaunchService>();
    private readonly IThemeService _theme = Substitute.For<IThemeService>();
    private readonly IMusicServerService _musicServers = Substitute.For<IMusicServerService>();
    private readonly IUIService _ui = Substitute.For<IUIService>();
    private readonly ICredentialLockerService _credentials = Substitute.For<ICredentialLockerService>();

    private readonly IMusicPlaybackService _discordPlayback = Substitute.For<IMusicPlaybackService>();
    private readonly IWindowService _trayWindow = Substitute.For<IWindowService>();
    private readonly IMusicPlaybackService _scrobblePlayback = Substitute.For<IMusicPlaybackService>();
    private readonly ILibraryReader _watcherReader = Substitute.For<ILibraryReader>();

    private readonly TaskCompletionSource _watcherStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _foldersRefreshed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly DiscordPresenceService _discord;
    private readonly ScrobbleCoordinator _scrobbling;
    private readonly LibraryFolderWatcher _watcher;
    private readonly SettingsViewModel _settingsViewModel;
    private readonly PlayerViewModel _player;
    private readonly MusicServerPrompts _musicServerPrompts;
    private readonly LaunchCoordinator _launch;

    public LaunchCoordinatorTests()
    {
        _equalizer.Presets.Returns(Array.Empty<EqualizerPreset>());
        _watcherReader.GetRootFoldersOnDiskAsync(Arg.Any<CancellationToken>()).Returns(_ =>
        {
            _watcherStarted.TrySetResult();
            return Task.FromResult<IReadOnlyList<Folder>>([]);
        });
        _library.Folders.RefreshOnStartupAsync().Returns(_ =>
        {
            _foldersRefreshed.TrySetResult();
            return Task.CompletedTask;
        });

        _discord = new DiscordPresenceService(Substitute.For<IConfiguration>(),
            NullLogger<DiscordPresenceService>.Instance, _discordPlayback, Substitute.For<IAlbumCoverService>(),
            _settings);
        _scrobbling = new ScrobbleCoordinator(_scrobblePlayback, [], _settings,
            Substitute.For<IListenBrainzAccount>(), NullLogger<ScrobbleCoordinator>.Instance, _time);
        _watcher = new LibraryFolderWatcher(_watcherReader, _library.Notifier, _library.Folders,
            NullLogger<LibraryFolderWatcher>.Instance, _time);
        var appInfo = Substitute.For<IAppInfoService>();
        var operation = new GlobalOperationViewModel();
        _settingsViewModel = new SettingsViewModel(_settings, appInfo, _autoLaunch, _dispatcher,
            new AppearanceSettingsViewModel(_settings, _ui, appInfo, _lifecycle, _dispatcher,
                NullLogger<AppearanceSettingsViewModel>.Instance, _time),
            new AudioSettingsViewModel(_equalizer, Substitute.For<IAudioPlayer>(), _settings, _ui,
                Substitute.For<ILoudnessAnalyzer>(), Substitute.For<IReplayGainService>(), operation, _dispatcher,
                NullLogger<AudioSettingsViewModel>.Instance, _time),
            new LibrarySettingsViewModel(_settings, _ui, _library.Folders, _musicServers, operation, _dispatcher,
                NullLogger<LibrarySettingsViewModel>.Instance, _time),
            new ScrobblingSettingsViewModel(_settings, _ui, Substitute.For<IListenBrainzScrobblerService>(),
                Substitute.For<IListenBrainzAccount>(), _dispatcher, NullLogger<ScrobblingSettingsViewModel>.Instance),
            new RomanizationPacksSettingsViewModel(Substitute.For<IRomanizationPackManager>(),
                NullLogger<RomanizationPacksSettingsViewModel>.Instance),
            new DataManagementSettingsViewModel(_ui, Substitute.For<IPlaylistExportService>(),
                Substitute.For<IBackupRestoreService>(), _lifecycle, Substitute.For<IAppDataReset>(),
                NullLogger<DataManagementSettingsViewModel>.Instance),
            NullLogger<SettingsViewModel>.Instance, _time);
        _player = new PlayerViewModel(_playback, Substitute.For<IMusicNavigationService>(), _dispatcher, _settings,
            _window, _library.Reader, _library.Listening, _library.Notifier, NullLogger<PlayerViewModel>.Instance, _ui,
            _time);
        _musicServerPrompts = new MusicServerPrompts(_musicServers, _playback, _ui, _dispatcher,
            NullLogger<MusicServerPrompts>.Instance);

        _launch = new LaunchCoordinator(_window,
            new WindowBehavior(_window, _lifecycle, _settings, _playback, _dispatcher,
                NullLogger<WindowBehavior>.Instance),
            _lifecycle, _library.Reader, _library.Folders, _watcher, _playback, _equalizer, _scrobbling, _discord,
            new TrayIconViewModel(_settings, Substitute.For<ITrayPopupService>(), _trayWindow, appInfo, _dispatcher,
                NullLogger<TrayIconViewModel>.Instance),
            _player, _settingsViewModel,
            new ThemeCoordinator(_theme, _settings, _playback, _dispatcher, NullLogger<ThemeCoordinator>.Instance),
            _musicServerPrompts,
            _dispatcher, _credentials, NullLogger<LaunchCoordinator>.Instance);
    }

    public void Dispose()
    {
        _player.Dispose();
        _settingsViewModel.Dispose();
        _watcher.Dispose();
        _scrobbling.Dispose();
        _discord.Dispose();
        _musicServerPrompts.Dispose();
    }

    [Fact]
    public async Task Start_StartsWhatNeedsNoDatabaseRightAwayAndTheRestOnceItIsMigrated()
    {
        var databaseReady = new TaskCompletionSource();

        var start = _launch.StartAsync(databaseReady.Task);

        _discordPlayback.Received().TrackChanged += Arg.Any<Action>();
        _trayWindow.Received().UIStateChanged += Arg.Any<Action>();
        await _equalizer.Received().InitializeAsync();
        _scrobblePlayback.DidNotReceive().ScrobbleEligibilityReached += Arg.Any<Action>();
        await _playback.DidNotReceiveWithAnyArgs().InitializeAsync(default);
        await _autoLaunch.DidNotReceive().IsEnabledAsync();
        await _watcherReader.DidNotReceiveWithAnyArgs().GetRootFoldersOnDiskAsync(default);
        await _library.Folders.DidNotReceive().RefreshOnStartupAsync();

        databaseReady.SetResult();
        await start;

        _scrobblePlayback.Received().ScrobbleEligibilityReached += Arg.Any<Action>();
        await _playback.Received().InitializeAsync(true);
        await _autoLaunch.Received().IsEnabledAsync();
        await Task.WhenAll(_watcherStarted.Task, _foldersRefreshed.Task).WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task Start_RemovesTheLastFmSessionAnEarlierVersionSaved()
    {
        await _launch.StartAsync(Task.CompletedTask);

        _credentials.Received(1).RemoveCredential("Nagi/LastFm");
        _credentials.DidNotReceive().RemoveCredential("Nagi/ListenBrainz");
    }

    [Fact]
    public async Task Start_ShowsTheMainContentOnceTheServicesAreUp_ThenThemesAndSyncsServersAndPrompts()
    {
        var playbackReady = new TaskCompletionSource();
        _playback.InitializeAsync(Arg.Any<bool>()).Returns(playbackReady.Task);
        var mainContentRequested = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var hasFolders = new TaskCompletionSource<bool>();
        _library.Reader.HasAnyFolderAsync(Arg.Any<CancellationToken>()).Returns(_ =>
        {
            mainContentRequested.TrySetResult();
            return hasFolders.Task;
        });

        var start = _launch.StartAsync(Task.CompletedTask);

        await _library.Reader.DidNotReceiveWithAnyArgs().HasAnyFolderAsync(default);
        playbackReady.SetResult();
        await mainContentRequested.Task.WaitAsync(TimeSpan.FromSeconds(5));
        _lifecycle.DidNotReceive().ShowMainShell();
        _theme.DidNotReceiveWithAnyArgs().SetTheme(default);
        _musicServers.DidNotReceive().StartPeriodicSync();
        _playback.ServerSongFailed += Raise.Event<Action<Song>>(new Song { Title = "Song" });
        await _musicServers.DidNotReceiveWithAnyArgs().CheckSongAsync(default!);

        hasFolders.SetResult(true);
        await start;

        _lifecycle.Received().ShowMainShell();
        _theme.ReceivedWithAnyArgs().SetTheme(default);
        _musicServers.Received().StartPeriodicSync();
        _playback.ServerSongFailed += Raise.Event<Action<Song>>(new Song { Title = "Song" });
        await _musicServers.ReceivedWithAnyArgs().CheckSongAsync(default!);
    }

    [Fact]
    public async Task Stop_EndsPlaybackAfterSavingTheSession_EvenWhenSavingFails()
    {
        _playback.SavePlaybackStateAsync().ThrowsAsync(new IOException());

        await _launch.StopAsync();

        Received.InOrder(() =>
        {
            _playback.SavePlaybackStateAsync();
            _playback.DisposeAsync().AsTask();
        });
    }
}
