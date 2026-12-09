using Nagi.Core.Library;
using Nagi.Core.Model;

namespace Nagi.Core.MusicServers;

public interface IServerLibrarySync
{
    Task<Folder> AddAsync(MusicServer server, string name);

    Task<bool> RemoveAsync(Guid folderId);

    Task SyncAsync(Guid folderId, IMusicServerClient client, IProgress<ScanProgress>? progress = null,
        CancellationToken cancellationToken = default);
}
