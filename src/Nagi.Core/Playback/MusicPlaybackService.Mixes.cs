namespace Nagi.Core.Playback;

public partial class MusicPlaybackService
{
    public ShuffleMode CurrentShuffleMode { get; private set; }

    private void SetShuffleMode(ShuffleMode mode, bool wasShuffled)
    {
        if (mode == CurrentShuffleMode && wasShuffled == IsShuffleEnabled) return;
        CurrentShuffleMode = mode;
        if (wasShuffled != IsShuffleEnabled) _settingsService.Set(PlaybackSettings.IsShuffleEnabled, IsShuffleEnabled);
        ShuffleModeChanged?.Invoke();
    }

    public async Task<bool> PlayMixAsync(IEnumerable<Guid> songIds, ShuffleMode mode, TimeSpan? duration = null,
        PlaybackContext? context = null, int avoidRecentDays = PlaybackLimits.DefaultAvoidRecentDays)
    {
        if (!Enum.IsDefined(mode)) throw new ArgumentOutOfRangeException(nameof(mode));
        if (duration is { } limit && (limit <= TimeSpan.Zero || limit > TimeSpan.FromMinutes(PlaybackLimits.MaxScheduledMinutes)))
            throw new ArgumentOutOfRangeException(nameof(duration));
        if (avoidRecentDays is < 0 or > PlaybackLimits.MaxAvoidRecentDays) throw new ArgumentOutOfRangeException(nameof(avoidRecentDays));

        var isEmpty = false;
        await RunPlaybackRequest(async request =>
        {
            var ids = songIds.ToHashSet();
            var transient = mode == ShuffleMode.Rediscover || _transientTracks.IsEmpty ? [] :
                ids.Select(_transientTracks.GetValueOrDefault).OfType<Model.Song>()
                    .Select(s => new MixCandidate(s.Id, s.PrimaryArtistName, s.DurationTicks)).ToList();
            var order = await Task.Run(async () =>
            {
                var candidates = await _listening.GetMixCandidatesAsync(ids, mode, avoidRecentDays, request);
                request.ThrowIfCancellationRequested();
                return PlaybackMixBuilder.Build(transient.Count == 0 ? candidates : candidates.Concat(transient), mode, duration);
            }, request);
            if (request.IsCancellationRequested) return;
            isEmpty = order.Count == 0;
            if (isEmpty) return;
            await PlayInternalAsync(order, 0, true, context ?? _currentContext, request, order, mode);
            if (duration.HasValue && !request.IsCancellationRequested) ScheduleStop(PlaybackStopMode.EndOfQueue);
        });
        return !isEmpty;
    }
}
