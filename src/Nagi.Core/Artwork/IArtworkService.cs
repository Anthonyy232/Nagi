using Nagi.Core.Model;

namespace Nagi.Core.Artwork;

public interface IArtworkService
{
    Task<Artist?> GetArtistDetailsAsync(Guid artistId, CancellationToken cancellationToken = default);

    Task<bool> UpdateArtistImageAsync(Guid artistId, string localFilePath);

    Task<bool> RemoveArtistImageAsync(Guid artistId);

    Task StartMetadataBackgroundFetchAsync();

    Task RunWithoutMetadataFetchAsync(Func<Task> action);
}
