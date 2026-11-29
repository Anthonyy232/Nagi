using AwesomeAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Nagi.Core.Model;
using Nagi.Core.Platform;
using Nagi.Core.Playback;
using Nagi.Core.Scrobbling;
using Nagi.Core.Settings;
using Nagi.Core.Tests.Utils;
using NSubstitute;
using Xunit;

namespace Nagi.Core.Tests.Scrobbling;

public sealed class ScrobbleCoordinatorTests : IDisposable
{
    private readonly ICredentialLockerService _credentials = Substitute.For<ICredentialLockerService>();
    private readonly SettingsService _settingsService;
    private readonly ILastFmAuthService _lastFmAuth = Substitute.For<ILastFmAuthService>();
    private readonly ScrobblingAccounts _accounts;
    private readonly IMusicPlaybackService _playback = Substitute.For<IMusicPlaybackService>();
    private readonly FakeTimeProvider _time = new();
    private readonly List<ScrobbleCoordinator> _coordinators = [];

    public ScrobbleCoordinatorTests()
    {
        _credentials.SaveCredential(default!, default!, default!).ReturnsForAnyArgs(true);
        _settingsService = TestSettings.Create();
        _accounts = TestSettings.Accounts(_settingsService, _credentials, _lastFmAuth);
    }

    public void Dispose()
    {
        foreach (var coordinator in _coordinators) coordinator.Dispose();
    }

    [Fact]
    public async Task Start_SendsWhatIsPendingInTheBackground()
    {
        var submitter = new FakeSubmitter { Block = true };
        var coordinator = Create(submitter);

        coordinator.Start();
        _time.Advance(ScrobbleCoordinator.CoalesceDelay);

        await submitter.WaitForRunsAsync(1);
    }

    [Fact]
    public async Task AFailedRun_DoesNotBlockTheDestinationsNextRun()
    {
        // Network failures are handled inside each destination; what escapes is unexpected, such as a database error.
        var failing = new FakeSubmitter { Failure = new InvalidOperationException("database unavailable") };
        Create(failing).Start();
        _time.Advance(ScrobbleCoordinator.CoalesceDelay);
        await failing.WaitForRunsAsync(1);

        _playback.ScrobbleEligibilityReached += Raise.Event<Action>();
        _time.Advance(ScrobbleCoordinator.CoalesceDelay);

        await failing.WaitForRunsAsync(2);
    }

    [Fact]
    public async Task Dispose_CancelsARunningSubmission()
    {
        var submitter = new FakeSubmitter { Block = true };
        var coordinator = Create(submitter);
        coordinator.Start();
        _time.Advance(ScrobbleCoordinator.CoalesceDelay);
        await submitter.WaitForRunsAsync(1);

        coordinator.Dispose();

        submitter.LastToken.IsCancellationRequested.Should().BeTrue();
    }

    [Fact]
    public async Task ConnectingAndDisconnecting_RunsOnlyTheAffectedDestinationOnce()
    {
        var lastFm = new FakeSubmitter
        {
            Settings = [ScrobblingSettings.LastFmScrobbling, ScrobblingSettings.LastFmNowPlaying],
            Account = ScrobblingAccount.LastFm
        };
        var listenBrainz = new FakeSubmitter
        {
            Settings = [ScrobblingSettings.ListenBrainzScrobbling, ScrobblingSettings.ListenBrainzEnabledSinceUtc],
            Account = ScrobblingAccount.ListenBrainz
        };
        var song = new Song { Title = "Breakwater" };
        _playback.CurrentTrack.Returns(song);
        _playback.CurrentListenHistoryId.Returns(7L);
        Create(lastFm, listenBrainz).Start();
        _time.Advance(ScrobbleCoordinator.CoalesceDelay);
        await Task.WhenAll(lastFm.WaitForRunsAsync(1), listenBrainz.WaitForRunsAsync(1));
        _lastFmAuth.GetAuthenticationTokenAsync().Returns(("token", "https://last.fm/auth"));
        _lastFmAuth.GetSessionAsync("token").Returns(("user", "session"));

        await _accounts.BeginLastFmSignInAsync();
        await _accounts.FinishLastFmSignInAsync();
        _time.Advance(ScrobbleCoordinator.CoalesceDelay);
        await lastFm.WaitForRunsAsync(2);
        await _accounts.ConnectListenBrainzAsync("token");
        _time.Advance(ScrobbleCoordinator.CoalesceDelay);
        await listenBrainz.WaitForRunsAsync(2);
        await _accounts.DisconnectLastFmAsync();
        _time.Advance(ScrobbleCoordinator.CoalesceDelay);
        await lastFm.WaitForRunsAsync(3);

        lastFm.Runs.Should().Be(3);
        lastFm.Announcements.Should().Be(2);
        listenBrainz.Runs.Should().Be(2);
        listenBrainz.Announcements.Should().Be(1);
    }

    [Fact]
    public async Task RequestsWhileARunWaits_JoinIt()
    {
        var submitter = new FakeSubmitter();
        Create(submitter).Start();

        for (var i = 0; i < 3; i++)
            _playback.ScrobbleEligibilityReached += Raise.Event<Action>();
        _time.Advance(ScrobbleCoordinator.CoalesceDelay);
        await submitter.WaitForRunsAsync(1);
        _playback.ScrobbleEligibilityReached += Raise.Event<Action>();
        _time.Advance(ScrobbleCoordinator.CoalesceDelay);
        await submitter.WaitForRunsAsync(2);

        submitter.Runs.Should().Be(2);
    }

    [Fact]
    public async Task RunsForOneDestination_TakeTurns()
    {
        var firstRun = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var submitter = new FakeSubmitter { Hold = firstRun.Task };
        Create(submitter).Start();
        _time.Advance(ScrobbleCoordinator.CoalesceDelay);
        await submitter.WaitForRunsAsync(1);

        _playback.ScrobbleEligibilityReached += Raise.Event<Action>();
        // From a pool thread the second run continues inside Advance, so it has got as far as it can before the first
        // run ends by the time Advance returns.
        await Task.Run(() => _time.Advance(ScrobbleCoordinator.CoalesceDelay));
        submitter.Runs.Should().Be(1);

        firstRun.SetResult();
        await submitter.WaitForRunsAsync(2);
    }

    [Fact]
    public async Task Dispose_StopsReactingToChanges()
    {
        var submitter = new FakeSubmitter { Settings = [ScrobblingSettings.LastFmScrobbling], Account = ScrobblingAccount.ListenBrainz };
        var coordinator = Create(submitter);
        coordinator.Start();
        coordinator.Dispose();

        _settingsService.Set(ScrobblingSettings.LastFmScrobbling, true);
        await _accounts.ConnectListenBrainzAsync("token");
        _playback.ScrobbleEligibilityReached += Raise.Event<Action>();
        _time.Advance(TimeSpan.FromHours(1));

        submitter.Runs.Should().Be(0);
    }

    [Fact]
    public async Task TrackChange_AnnouncesEachListenOnceAndNotARestoredTrack()
    {
        var submitter = Substitute.For<IListenSubmitter>();
        Create(submitter).Start();
        var song = new Song { Title = "Breakwater" };
        _playback.CurrentTrack.Returns(song);

        _playback.TrackChanged += Raise.Event<Action>();
        _playback.CurrentListenHistoryId.Returns(7L);
        _playback.TrackChanged += Raise.Event<Action>();
        _playback.TrackChanged += Raise.Event<Action>();
        _playback.CurrentListenHistoryId.Returns(8L);
        _playback.TrackChanged += Raise.Event<Action>();

        await submitter.Received(2).UpdateNowPlayingAsync(song);
    }

    [Fact]
    public async Task PlayingARestoredTrack_AnnouncesIt()
    {
        var submitter = Substitute.For<IListenSubmitter>();
        Create(submitter).Start();
        var song = new Song { Title = "Breakwater" };
        _playback.CurrentTrack.Returns(song);
        _playback.TrackChanged += Raise.Event<Action>();

        _playback.CurrentListenHistoryId.Returns(7L);
        _playback.PlaybackStateChanged += Raise.Event<Action>();
        _playback.PlaybackStateChanged += Raise.Event<Action>();

        await submitter.Received(1).UpdateNowPlayingAsync(song);
    }

    [Fact]
    public async Task Retry_RunsEveryQuarterHour()
    {
        var submitter = new FakeSubmitter();
        Create(submitter).Start();
        _time.Advance(ScrobbleCoordinator.CoalesceDelay);
        await submitter.WaitForRunsAsync(1);

        _time.Advance(TimeSpan.FromMinutes(14));
        submitter.Runs.Should().Be(1);
        _time.Advance(TimeSpan.FromMinutes(1));
        _time.Advance(ScrobbleCoordinator.CoalesceDelay);
        await submitter.WaitForRunsAsync(2);
        _time.Advance(TimeSpan.FromMinutes(15));
        _time.Advance(ScrobbleCoordinator.CoalesceDelay);
        await submitter.WaitForRunsAsync(3);
    }

    private ScrobbleCoordinator Create(params IListenSubmitter[] submitters)
    {
        var coordinator = new ScrobbleCoordinator(_playback, submitters, _settingsService, _accounts,
            NullLogger<ScrobbleCoordinator>.Instance, _time);
        _coordinators.Add(coordinator);
        return coordinator;
    }

    private sealed class FakeSubmitter : IListenSubmitter
    {
        private readonly SemaphoreSlim _runs = new(0);
        private int _runCount;
        private int _announcements;

        public bool Block { get; init; }
        public Task? Hold { get; init; }
        public Exception? Failure { get; init; }
        public CancellationToken LastToken { get; private set; }
        public int Runs => Volatile.Read(ref _runCount);
        public int Announcements => Volatile.Read(ref _announcements);

        public string Name => "fake";
        public IReadOnlyCollection<Setting> Settings { get; init; } = [];
        public ScrobblingAccount? Account { get; init; }

        public Task UpdateNowPlayingAsync(Song song)
        {
            Interlocked.Increment(ref _announcements);
            return Task.CompletedTask;
        }

        public Task SubmitPendingAsync(CancellationToken cancellationToken)
        {
            LastToken = cancellationToken;
            Interlocked.Increment(ref _runCount);
            _runs.Release();
            if (Failure is not null) return Task.FromException(Failure);
            if (Hold is not null) return Hold;
            return Block ? Task.Delay(Timeout.Infinite, cancellationToken) : Task.CompletedTask;
        }

        public async Task WaitForRunsAsync(int count)
        {
            while (Runs < count)
                (await _runs.WaitAsync(TimeSpan.FromSeconds(5))).Should().BeTrue();
        }
    }
}
