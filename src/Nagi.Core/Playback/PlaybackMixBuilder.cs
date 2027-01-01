using System.Runtime.InteropServices;

namespace Nagi.Core.Playback;

internal static class PlaybackMixBuilder
{
    public static List<Guid> Build(IEnumerable<MixCandidate> candidates, ShuffleMode mode, TimeSpan? duration = null,
        Random? random = null)
    {
        random ??= Random.Shared;
        var capacity = candidates.TryGetNonEnumeratedCount(out var count) ? count : 0;
        var seen = new HashSet<Guid>(capacity);
        var eligible = mode == ShuffleMode.Random ? new List<MixCandidate>(capacity) : null;
        var artists = new Dictionary<string, List<MixCandidate>>(StringComparer.OrdinalIgnoreCase);
        var remaining = duration?.Ticks;
        var shortest = long.MaxValue;
        foreach (var candidate in candidates)
        {
            if (remaining.HasValue && (candidate.DurationTicks <= 0 || candidate.DurationTicks > remaining.Value)) continue;
            if (!seen.Add(candidate.Id)) continue;
            if (eligible is not null)
                eligible.Add(candidate);
            else
                (CollectionsMarshal.GetValueRefOrAddDefault(artists, candidate.Artist, out _) ??= []).Add(candidate);
            shortest = Math.Min(shortest, candidate.DurationTicks);
        }
        if (seen.Count == 0) return [];
        var result = new List<Guid>(duration.HasValue ? 0 : seen.Count);
        if (eligible is not null)
        {
            random.Shuffle(CollectionsMarshal.AsSpan(eligible));
            foreach (var candidate in eligible)
            {
                TryAppend(candidate);
                if (remaining < shortest) break;
            }
            return result;
        }

        var shuffled = artists.Values.ToArray();
        random.Shuffle(shuffled);
        var groups = new PriorityQueue<List<MixCandidate>, int>(shuffled.Length);
        foreach (var tracks in shuffled) groups.Enqueue(tracks, -tracks.Count);

        List<MixCandidate>? previous = null;
        while (groups.TryPeek(out var tracks, out _))
        {
            var requeue = tracks;
            if (TryAppend(TakeRandom(tracks)))
            {
                if (remaining < shortest) return result;
                requeue = previous;
                previous = tracks;
            }
            if (requeue is { Count: > 0 }) groups.DequeueEnqueue(requeue, -requeue.Count);
            else groups.Dequeue();
        }
        while (previous is { Count: > 0 })
        {
            TryAppend(TakeRandom(previous));
            if (remaining < shortest) break;
        }
        return result;

        bool TryAppend(MixCandidate candidate)
        {
            if (candidate.DurationTicks > remaining) return false;
            remaining -= candidate.DurationTicks;
            result.Add(candidate.Id);
            return true;
        }

        MixCandidate TakeRandom(List<MixCandidate> tracks)
        {
            var index = random.Next(tracks.Count);
            var track = tracks[index];
            tracks[index] = tracks[^1];
            tracks.RemoveAt(tracks.Count - 1);
            return track;
        }
    }
}
