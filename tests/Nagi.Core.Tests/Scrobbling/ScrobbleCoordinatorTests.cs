using System.Threading.Channels;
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
    private readonly ListenBrainzAccount _listenBrainzAccount;
    private readonly IMusicPlaybackService _playback = Substitute.For<IMusicPlaybackService>();
    private readonly FakeTimeProvider _time = new();
    private readonly List<ScrobbleCoordinator> _coordinators = [];

    public ScrobbleCoordinatorTests()
    {
        _credentials.SaveCredential(default!, default!, default!).ReturnsForAnyArgs(true);
        _settingsService = TestSettings.Create();
        _listenBrainzAccount = TestSettings.ListenBrainzAccount(_settingsService, _credentials);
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
    public async Task ConnectingAndDisconnecting_OnlyRefreshesListenBrainz()
    {
        var submitter = new FakeSubmitter
        {
            Settings = [ScrobblingSettings.ListenBrainzScrobbling, ScrobblingSettings.ListenBrainzEnabledSinceUtc]
        };
        var song = new Song { Title = "Breakwater" };
        _playback.CurrentTrack.Returns(song);
        _playback.CurrentListenHistoryId.Returns(7L);
        var lastFm = new FakeSubmitter { Settings = [ScrobblingSettings.LastFmEnabledSinceUtc] };
        Create(submitter, lastFm).Start();
        _time.Advance(ScrobbleCoordinator.CoalesceDelay);
        await Task.WhenAll(submitter.WaitForRunsAsync(1), lastFm.WaitForRunsAsync(1));

        _listenBrainzAccount.Connect("token");
        _time.Advance(ScrobbleCoordinator.CoalesceDelay);
        await submitter.WaitForRunsAsync(2);
        _listenBrainzAccount.Disconnect();
        _time.Advance(ScrobbleCoordinator.CoalesceDelay);
        await submitter.WaitForRunsAsync(3);

        submitter.Runs.Should().Be(3);
        submitter.Announcements.Should().Be(2);
        lastFm.Runs.Should().Be(1);
        lastFm.Announcements.Should().Be(0);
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
        await Task.Run(() => _time.Advance(ScrobbleCoordinator.CoalesceDelay));
        submitter.Runs.Should().Be(1);

        firstRun.SetResult();
        await submitter.WaitForRunsAsync(2);
    }

    [Fact]
    public async Task Dispose_StopsReactingToChanges()
    {
        var submitter = new FakeSubmitter { Settings = [ScrobblingSettings.ListenBrainzScrobbling] };
        var coordinator = Create(submitter);
        coordinator.Start();
        coordinator.Dispose();

        _settingsService.Set(ScrobblingSettings.ListenBrainzScrobbling, true);
        _listenBrainzAccount.Connect("token");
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
        var coordinator = new ScrobbleCoordinator(_playback, submitters, _settingsService, _listenBrainzAccount,
            NullLogger<ScrobbleCoordinator>.Instance, _time);
        _coordinators.Add(coordinator);
        return coordinator;
    }

    private sealed class FakeSubmitter : IListenSubmitter
    {
        private readonly Channel<bool> _runs = Channel.CreateUnbounded<bool>();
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

        public Task UpdateNowPlayingAsync(Song song)
        {
            Interlocked.Increment(ref _announcements);
            return Task.CompletedTask;
        }

        public Task SubmitPendingAsync(CancellationToken cancellationToken)
        {
            LastToken = cancellationToken;
            Interlocked.Increment(ref _runCount);
            _runs.Writer.TryWrite(true);
            if (Failure is not null) return Task.FromException(Failure);
            if (Hold is not null) return Hold;
            return Block ? Task.Delay(Timeout.Infinite, cancellationToken) : Task.CompletedTask;
        }

        public async Task WaitForRunsAsync(int count)
        {
            while (Runs < count)
                await _runs.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
        }
    }
}
