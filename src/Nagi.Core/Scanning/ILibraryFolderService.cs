using Nagi.Core.Library;
using Nagi.Core.Model;

namespace Nagi.Core.Scanning;

public interface ILibraryFolderService
{
    Task<Folder?> AddFolderAsync(string path);

    Task<bool> RemoveFolderAsync(Guid folderId);

    Task<bool> RescanFolderForMusicAsync(Guid folderId, IProgress<ScanProgress>? progress = null,
        CancellationToken cancellationToken = default);

    Task<bool> RefreshFolderInBackgroundAsync(Guid folderId, CancellationToken cancellationToken = default);

    Task<bool> ForceRescanMetadataAsync(IProgress<ScanProgress>? progress = null,
        CancellationToken cancellationToken = default);

    Task RefreshOnStartupAsync();
}
