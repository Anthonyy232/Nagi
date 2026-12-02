namespace Nagi.Core.MusicServers;

/// <param name="SongIds">The server's IDs for the playlist's songs, in order. A song can appear more than once.</param>
public sealed record ServerPlaylist(string RemoteId, string Name, DateTime? CreatedUtc, IReadOnlyList<string> SongIds);
