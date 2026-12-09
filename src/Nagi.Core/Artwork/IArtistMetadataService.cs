namespace Nagi.Core.Artwork;

public record ArtistMetadataResult(string? MusicBrainzId, string? ImageUrl, string? Biography, string? BiographySource,
    bool IsConclusive);

public interface IArtistMetadataService
{
    Task<ArtistMetadataResult?> FindAsync(string artistName, string? musicBrainzId,
        CancellationToken cancellationToken = default);
}
