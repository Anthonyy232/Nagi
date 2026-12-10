using Nagi.Core.Model;
using System.Linq.Expressions;

namespace Nagi.Core.Listening;

public static class ListenRules
{
    public const PlaybackEndReason UnfinishedEndReason = PlaybackEndReason.PausedAndAbandoned;

    public static bool IsEligible(TimeSpan duration, TimeSpan position) =>
        duration.TotalSeconds > 30 && (position.TotalSeconds >= duration.TotalSeconds / 2 || position.TotalMinutes >= 4);

    public static Expression<Func<ListenHistory, bool>> CountsAsPlay { get; } =
        listen => listen.IsEligibleForScrobbling || listen.EndReason == PlaybackEndReason.Finished;

    public static bool CountsAsSkip(ListenHistory listen) =>
        listen.EndReason == PlaybackEndReason.Skipped && !listen.IsEligibleForScrobbling;
}
