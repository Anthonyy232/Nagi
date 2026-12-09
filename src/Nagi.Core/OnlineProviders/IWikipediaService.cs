namespace Nagi.Core.OnlineProviders;

public interface IWikipediaService
{
    Task<ServiceResult<string>> GetArtistBiographyAsync(
        string musicBrainzId, string? languageCode = null, CancellationToken cancellationToken = default);
}
