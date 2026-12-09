namespace Nagi.Core.OnlineProviders;

public interface ITheAudioDbService
{
    Task<ServiceResult<TheAudioDbArtistInfo>> GetArtistMetadataAsync(
        string musicBrainzId,
        string? languageCode = null,
        CancellationToken cancellationToken = default);
}

public record TheAudioDbArtistInfo(
    string? Biography,
    string? ThumbUrl,
    string? FanartUrl
);
