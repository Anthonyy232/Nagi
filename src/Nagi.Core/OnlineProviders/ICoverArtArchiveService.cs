namespace Nagi.Core.OnlineProviders;

public interface ICoverArtArchiveService
{
    Task<ServiceResult<string>> GetReleaseCoverUrlAsync(string releaseId, CancellationToken cancellationToken = default);

    Task<ServiceResult<string>> GetReleaseGroupCoverUrlAsync(string releaseGroupId, CancellationToken cancellationToken = default);
}
