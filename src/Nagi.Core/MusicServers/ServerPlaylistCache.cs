using System.Net.Http.Headers;

namespace Nagi.Core.MusicServers;

internal sealed class ServerPlaylistCache
{
    private const int MaxCachedTracks = 16_384;
    private Dictionary<string, Entry> _playlists = [];

    internal sealed record Entry(ServerPlaylist Playlist, EntityTagHeaderValue? Tag);

    public async Task<IReadOnlyList<ServerPlaylist>> RefreshAsync<T>(IReadOnlyList<T> summaries, Func<T, string> getId,
        Func<T, Entry?, CancellationToken, Task<Entry>> fetch, Action<int, int>? reportProgress,
        CancellationToken cancellationToken)
    {
        var previous = _playlists;
        var updated = new Dictionary<string, Entry>();
        var remaining = MaxCachedTracks;
        var playlists = new List<ServerPlaylist>(summaries.Count);
        for (var index = 0; index < summaries.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            reportProgress?.Invoke(index + 1, summaries.Count);
            var summary = summaries[index];
            var key = getId(summary);
            Entry entry;
            try
            {
                entry = await fetch(summary, previous.GetValueOrDefault(key), cancellationToken).ConfigureAwait(false);
            }
            catch (MusicServerException ex) when (ex.Error == MusicServerError.NotFound)
            {
                continue;
            }

            playlists.Add(entry.Playlist);
            var count = entry.Playlist.SongIds.Count;
            if (entry.Tag is not null && count > 0 && count <= remaining && updated.TryAdd(key, entry))
                remaining -= count;
        }

        _playlists = updated;
        return playlists;
    }
}
