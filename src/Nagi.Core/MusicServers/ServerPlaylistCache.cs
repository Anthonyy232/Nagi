using System.Net.Http.Headers;

namespace Nagi.Core.MusicServers;

internal sealed class ServerPlaylistCache
{
    private const int MaxCachedTracks = 16_384;
    private readonly Dictionary<string, Entry> _playlists = [];
    private int _remaining = MaxCachedTracks;

    internal sealed record Entry(ServerPlaylist Playlist, EntityTagHeaderValue Tag);

    public Entry? Find(string id) => _playlists.GetValueOrDefault(id);

    public void Remember(ServerPlaylist playlist, HttpResponseMessage response, Entry? previous)
    {
        var tag = MusicServerHttp.CacheTag(response, previous?.Tag);
        if (tag is null || playlist.SongIds.Count == 0 || playlist.SongIds.Count > _remaining) return;

        if (_playlists.TryAdd(playlist.RemoteId, new Entry(playlist, tag)))
            _remaining -= playlist.SongIds.Count;
    }
}
