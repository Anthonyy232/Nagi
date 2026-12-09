namespace Nagi.Core.MusicServers;

public interface IMusicServerClient
{
    IAsyncEnumerable<IReadOnlyList<ServerSongMetadata>> GetSongsAsync(CancellationToken cancellationToken);

    Task<IReadOnlyList<ServerPlaylist>> GetPlaylistsAsync(CancellationToken cancellationToken);

    Task<byte[]?> GetCoverArtAsync(string coverArtId, CancellationToken cancellationToken);

    /// <summary>
    ///     A URL that streams the original file. It carries the credentials itself because the player can't send
    ///     headers, and it must carry them in its query and nowhere else: logs drop URL queries
    ///     (<see cref="Nagi.Core.Platform.UrlRedaction" />), not paths.
    /// </summary>
    Uri GetStreamUri(string songId);

    Task CheckSongAsync(string songId, CancellationToken cancellationToken);

    Task<string?> GetLyricsAsync(string songId, CancellationToken cancellationToken);

    Task ReportPlayedAsync(string songId, DateTime playedUtc, CancellationToken cancellationToken);

    Task SetFavoriteAsync(IReadOnlyCollection<string> songIds, bool isFavorite, CancellationToken cancellationToken);

    Task SignOutAsync(CancellationToken cancellationToken);
}
