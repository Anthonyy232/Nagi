using Nagi.Core.Model;
using Nagi.Core.Playback;

namespace Nagi.Core.Listening;

public interface IListeningService
{
    Task<bool> SetSongsLovedAsync(IEnumerable<Guid> songIds, bool loved);

    Task<long?> StartListenSessionAsync(Guid songId, PlaybackContext context);

    Task FinalizeListenSessionAsync(long listenHistoryId, TimeSpan finalDuration, PlaybackEndReason endReason);

    Task<bool> MarkListenAsEligibleForScrobblingAsync(long listenHistoryId);

    Task ClearListenHistoryAsync();

    Task<IReadOnlyList<RecentListen>> GetRecentListensAsync(string searchTerm, int skip, int take, CancellationToken token = default);

    Task<RediscoverySuggestion?> GetRediscoverySuggestionAsync(CancellationToken token = default);

    Task<IReadOnlyList<MixCandidate>> GetMixCandidatesAsync(IEnumerable<Guid> songIds, ShuffleMode mode = ShuffleMode.Random,
        int avoidRecentDays = PlaybackLimits.DefaultAvoidRecentDays, CancellationToken token = default);
}
