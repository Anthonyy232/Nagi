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
        if (eligible is not null) random.Shuffle(CollectionsMarshal.AsSpan(eligible));
        var result = new List<Guid>(duration.HasValue ? 0 : seen.Count);
        foreach (var candidate in eligible ?? SpaceArtists(artists.Values, random))
        {
            if (remaining.HasValue)
            {
                if (candidate.DurationTicks > remaining.Value) continue;
                remaining -= candidate.DurationTicks;
            }
            result.Add(candidate.Id);
            if (remaining < shortest) break;
        }
        return result;
    }

    private static IEnumerable<MixCandidate> SpaceArtists(IEnumerable<List<MixCandidate>> artists, Random random)
    {
        var shuffled = artists.ToArray();
        random.Shuffle(shuffled);
        var groups = new PriorityQueue<List<MixCandidate>, int>(shuffled.Length);
        foreach (var tracks in shuffled) groups.Enqueue(tracks, -tracks.Count);

        List<MixCandidate>? previous = null;
        while (groups.Count > 0)
        {
            previous = previous is { Count: > 0 }
                ? groups.DequeueEnqueue(previous, -previous.Count)
                : groups.Dequeue();
            yield return TakeRandom(previous);
        }
        while (previous is { Count: > 0 }) yield return TakeRandom(previous);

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
