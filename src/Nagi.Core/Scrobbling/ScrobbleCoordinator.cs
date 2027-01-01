using Microsoft.Extensions.Logging;
using Nagi.Core.Model;
using Nagi.Core.Playback;
using Nagi.Core.Settings;
using Nagi.Core.Threading;

namespace Nagi.Core.Scrobbling;

public sealed class ScrobbleCoordinator : IDisposable
{
    private static readonly TimeSpan RetryInterval = TimeSpan.FromMinutes(15);

    internal static readonly TimeSpan CoalesceDelay = TimeSpan.FromMilliseconds(250);

    private readonly IMusicPlaybackService _playback;
    private readonly IReadOnlyList<Destination> _destinations;
    private readonly SettingsService _settingsService;
    private readonly IListenBrainzAccount _listenBrainzAccount;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<ScrobbleCoordinator> _logger;
    private readonly CancellationTokenSource _shutdownCts = new();
    private readonly CancellationToken _shutdown;
    private ITimer? _retryTimer;
    private long? _nowPlayingListenId;
    private bool _isStarted;

    public ScrobbleCoordinator(
        IMusicPlaybackService playback,
        IEnumerable<IListenSubmitter> submitters,
        SettingsService settingsService,
        IListenBrainzAccount listenBrainzAccount,
        ILogger<ScrobbleCoordinator> logger,
        TimeProvider? timeProvider = null)
    {
        _playback = playback;
        _destinations = submitters.Select(submitter => new Destination(submitter)).ToList();
        _settingsService = settingsService;
        _listenBrainzAccount = listenBrainzAccount;
        _logger = logger;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _shutdown = _shutdownCts.Token;
    }

    public void Start()
    {
        if (_isStarted) return;
        _isStarted = true;
        _playback.TrackChanged += AnnounceCurrentListen;
        _playback.PlaybackStateChanged += AnnounceCurrentListen;
        _playback.ScrobbleEligibilityReached += OnScrobbleEligibilityReached;
        _settingsService.SettingChanged += OnSettingChanged;
        _listenBrainzAccount.Changed += OnListenBrainzAccountChanged;
        RequestRuns(_destinations, announce: false);
        _retryTimer = _timeProvider.CreateTimer(_ => RequestRuns(_destinations, announce: false), null, RetryInterval,
            RetryInterval);
    }

    public void Dispose()
    {
        if (_shutdownCts.IsCancellationRequested) return;
        _playback.TrackChanged -= AnnounceCurrentListen;
        _playback.PlaybackStateChanged -= AnnounceCurrentListen;
        _playback.ScrobbleEligibilityReached -= OnScrobbleEligibilityReached;
        _settingsService.SettingChanged -= OnSettingChanged;
        _listenBrainzAccount.Changed -= OnListenBrainzAccountChanged;
        _retryTimer?.Dispose();
        _shutdownCts.Cancel();
        _shutdownCts.Dispose();
        foreach (var destination in _destinations) destination.Dispose();
    }

    private void AnnounceCurrentListen()
    {
        if (CurrentListen() is not { } song || _playback.CurrentListenHistoryId == _nowPlayingListenId) return;
        _nowPlayingListenId = _playback.CurrentListenHistoryId;
        _ = Task.WhenAll(_destinations.Select(destination => destination.Submitter.UpdateNowPlayingAsync(song)));
    }

    private void OnScrobbleEligibilityReached() =>
        RequestRuns(_destinations, announce: false);

    private void OnSettingChanged(Setting setting) =>
        RequestRuns(_destinations.Where(destination => destination.Submitter.Settings.Contains(setting)), announce: true);

    private void OnListenBrainzAccountChanged() =>
        OnSettingChanged(ScrobblingSettings.ListenBrainzEnabledSinceUtc);

    private Song? CurrentListen() =>
        _playback.CurrentListenHistoryId is null ? null : _playback.CurrentTrack;

    private void RequestRuns(IEnumerable<Destination> destinations, bool announce)
    {
        foreach (var destination in destinations)
        {
            if (announce) destination.RequestAnnounce();
            _ = RunAsync(destination);
        }
    }

    private async Task RunAsync(Destination destination)
    {
        if (Interlocked.Exchange(ref destination.RunQueued, 1) == 1) return;
        try
        {
            await Task.Delay(CoalesceDelay, _timeProvider, _shutdown).ConfigureAwait(false);
            await destination.RunLock.WaitAsync(_shutdown).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        Volatile.Write(ref destination.RunQueued, 0);
        try
        {
            if (destination.TakeAnnounceRequest() && CurrentListen() is { } song)
                await destination.Submitter.UpdateNowPlayingAsync(song).ConfigureAwait(false);
            await destination.Submitter.SubmitPendingAsync(_shutdown).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (_shutdown.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Couldn't send pending listens to {Destination}.", destination.Submitter.Name);
        }
        finally
        {
            destination.RunLock.Release();
        }
    }

    private sealed class Destination(IListenSubmitter submitter) : IDisposable
    {
        public readonly SemaphoreSlim RunLock = new(1, 1);
        public int RunQueued;
        private int _announceRequested;

        public IListenSubmitter Submitter { get; } = submitter;

        public void RequestAnnounce() => Volatile.Write(ref _announceRequested, 1);

        public bool TakeAnnounceRequest() => Interlocked.Exchange(ref _announceRequested, 0) == 1;

        public void Dispose() => RunLock.DisposeWhenIdle();
    }
}
