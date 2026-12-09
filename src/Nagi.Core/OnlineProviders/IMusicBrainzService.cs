namespace Nagi.Core.OnlineProviders;

public interface IMusicBrainzService
{
    Task<ServiceResult<string>> SearchArtistAsync(string artistName, CancellationToken cancellationToken = default);

    Task<ServiceResult<string>> SearchReleaseGroupAsync(string albumTitle, string artistName,
        CancellationToken cancellationToken = default);
}
