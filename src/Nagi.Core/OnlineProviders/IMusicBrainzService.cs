namespace Nagi.Core.OnlineProviders;

public interface IMusicBrainzService
{
    /// <returns>The matching MBID, no match, or a retryable provider failure.</returns>
    Task<ServiceResult<string>> SearchArtistAsync(string artistName, CancellationToken cancellationToken = default);

    /// <returns>The matching MBID, no match, or a retryable provider failure.</returns>
    Task<ServiceResult<string>> SearchReleaseGroupAsync(string albumTitle, string artistName,
        CancellationToken cancellationToken = default);
}
