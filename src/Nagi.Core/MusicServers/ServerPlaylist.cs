namespace Nagi.Core.MusicServers;

public sealed record ServerPlaylist(string RemoteId, string Name, DateTime? CreatedUtc, IReadOnlyList<string> SongIds);
