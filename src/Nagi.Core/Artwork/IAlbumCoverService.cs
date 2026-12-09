using Nagi.Core.OnlineProviders;

namespace Nagi.Core.Artwork;

public record AlbumCoverQuery(string Title, string ArtistName, string? ReleaseId = null, string? ReleaseGroupId = null);

public interface IAlbumCoverService
{
    Task<ServiceResult<string>?> FindCoverUrlAsync(AlbumCoverQuery album, CancellationToken cancellationToken = default);
}
