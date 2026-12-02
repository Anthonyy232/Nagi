namespace Nagi.Core.OnlineProviders;

public interface IAppleMusicService
{
    Task<ServiceResult<string>> GetAlbumCoverUrlAsync(string albumTitle, string artistName,
        CancellationToken cancellationToken = default);
}
