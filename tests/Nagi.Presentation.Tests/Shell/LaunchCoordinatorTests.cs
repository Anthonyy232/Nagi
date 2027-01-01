using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Nagi.Core.Artwork;
using Nagi.Core.Library;
using Nagi.Core.Model;
using Nagi.Core.MusicServers;
using Nagi.Core.Platform;
using Nagi.Core.Playback;
using Nagi.Core.Presence;
using Nagi.Core.Scanning;
using Nagi.Core.Scrobbling;
using Nagi.Core.Settings;
using Nagi.Presentation.Common;
using Nagi.Presentation.MusicServers;
using Nagi.Presentation.Navigation;
using Nagi.Presentation.Player;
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
    private readonly IThemeService _theme = Substitute.For<IThemeService>();
    private readonly IMusicServerService _musicServers = Substitute.For<IMusicServerService>();
    private readonly IUIService _ui = Substitute.For<IUIService>();

    private readonly IDictionary<string, object> _discordSettings = Substitute.For<IDictionary<string, object>>();
    private readonly IMusicPlaybackService _discordPlayback = Substitute.For<IMusicPlaybackService>();
    private readonly IWindowService _trayWindow = Substitute.For<IWindowService>();
    private readonly IMusicPlaybackService _scrobblePlayback = Substitute.For<IMusicPlaybackService>();
    private readonly ILibraryReader _watcherReader = Substitute.For<ILibraryReader>();

    private readonly TaskCompletionSource _watcherStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _foldersRefreshed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly DiscordPresenceService _discord;
    private readonly ScrobbleCoordinator _scrobbling;
    private readonly LibraryFolderWatcher _watcher;
    private readonly PlayerViewModel _player;
    private readonly MusicServerPrompts _musicServerPrompts;
    private readonly LaunchCoordinator _launch;

    public LaunchCoordinatorTests()
    {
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
            TestSettings.Create(_discordSettings));
        _scrobbling = new ScrobbleCoordinator(_scrobblePlayback, [], _settings,
            Substitute.For<IListenBrainzAccount>(), NullLogger<ScrobbleCoordinator>.Instance, _time);
        _watcher = new LibraryFolderWatcher(_watcherReader, _library.Notifier, _library.Folders,
            NullLogger<LibraryFolderWatcher>.Instance, _time);
        var appInfo = Substitute.For<IAppInfoService>();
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
            _player,
            new ThemeCoordinator(_theme, _settings, _playback, _dispatcher, NullLogger<ThemeCoordinator>.Instance),
            _musicServerPrompts,
            _dispatcher, NullLogger<LaunchCoordinator>.Instance);
    }

    public void Dispose()
    {
        _player.Dispose();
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

        _discordSettings.Received().TryGetValue(PresenceSettings.DiscordRichPresence.Key, out _);
        _discordPlayback.DidNotReceive().TrackChanged += Arg.Any<Action>();
        _trayWindow.Received().UIStateChanged += Arg.Any<Action>();
        await _equalizer.Received().InitializeAsync();
        _scrobblePlayback.DidNotReceive().ScrobbleEligibilityReached += Arg.Any<Action>();
        await _playback.DidNotReceiveWithAnyArgs().InitializeAsync(default);
        await _library.Reader.DidNotReceiveWithAnyArgs().HasAnyFolderAsync(default);
        await _watcherReader.DidNotReceiveWithAnyArgs().GetRootFoldersOnDiskAsync(default);
        await _library.Folders.DidNotReceive().RefreshOnStartupAsync();

        databaseReady.SetResult();
        await start;

        _lifecycle.Received().ShowOnboarding();
        _scrobblePlayback.Received().ScrobbleEligibilityReached += Arg.Any<Action>();
        await _playback.Received().InitializeAsync(true);
        await Task.WhenAll(_watcherStarted.Task, _foldersRefreshed.Task).WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Start_WaitsForBothPlaybackAndTheFolderCheckBeforeShowingTheShell(bool playbackFinishesFirst)
    {
        var playbackReady = new TaskCompletionSource();
        _playback.InitializeAsync(Arg.Any<bool>()).Returns(playbackReady.Task);
        var folderCheckStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var hasFolders = new TaskCompletionSource<bool>();
        _library.Reader.HasAnyFolderAsync(Arg.Any<CancellationToken>()).Returns(_ =>
        {
            folderCheckStarted.TrySetResult();
            return hasFolders.Task;
        });

        var start = _launch.StartAsync(Task.CompletedTask);

        await folderCheckStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        if (playbackFinishesFirst) playbackReady.SetResult();
        else hasFolders.SetResult(true);

        _lifecycle.DidNotReceive().ShowMainShell();
        _lifecycle.DidNotReceive().ShowOnboarding();
        _theme.DidNotReceiveWithAnyArgs().SetTheme(default);
        _musicServers.DidNotReceive().StartPeriodicSync();
        _playback.ServerSongFailed += Raise.Event<Action<Song>>(new Song { Title = "Song" });
        await _musicServers.DidNotReceiveWithAnyArgs().CheckSongAsync(default!);

        if (playbackFinishesFirst) hasFolders.SetResult(true);
        else playbackReady.SetResult();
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
