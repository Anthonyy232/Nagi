namespace Nagi.Core.OnlineProviders;

public interface ICoverArtArchiveService
{
    Task<ServiceResult<string>> GetReleaseCoverUrlAsync(string releaseId, CancellationToken cancellationToken = default);

    /// <summary>Gets the front cover MusicBrainz picked to represent a release group.</summary>
    Task<ServiceResult<string>> GetReleaseGroupCoverUrlAsync(string releaseGroupId, CancellationToken cancellationToken = default);
}
