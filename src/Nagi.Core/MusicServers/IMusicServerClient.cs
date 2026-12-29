namespace Nagi.Core.MusicServers;

public interface IMusicServerClient
{
    IAsyncEnumerable<IReadOnlyList<ServerSongMetadata>> GetSongsAsync(CancellationToken cancellationToken);

    Task<IReadOnlyList<ServerPlaylist>> GetPlaylistsAsync(CancellationToken cancellationToken, Action<int, int>? reportProgress = null);

    Task<byte[]?> GetCoverArtAsync(string coverArtId, CancellationToken cancellationToken);

    /// <summary>
    ///     Returns the original file's stream URL. The player cannot send headers, so put credentials only in the query.
    ///     <see cref="Nagi.Core.Platform.UrlRedaction" /> leaves paths visible in logs.
    /// </summary>
    Uri GetStreamUri(string songId);

    Task CheckSongAsync(string songId, CancellationToken cancellationToken);

    Task<string?> GetLyricsAsync(string songId, CancellationToken cancellationToken);

    Task ReportPlayedAsync(string songId, DateTime playedUtc, CancellationToken cancellationToken);

    Task SetFavoriteAsync(IReadOnlyCollection<string> songIds, bool isFavorite, CancellationToken cancellationToken);

    Task SignOutAsync(CancellationToken cancellationToken);
}
