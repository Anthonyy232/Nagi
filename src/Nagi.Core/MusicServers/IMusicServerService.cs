using Nagi.Core.Library;
using Nagi.Core.Model;
using Nagi.Core.Scrobbling;

namespace Nagi.Core.MusicServers;

public interface IMusicServerService
{
    event Action<Guid>? SignInRejected;

    bool SupportsApiKey(MusicServerKind kind);

    Task<Folder> AddAsync(MusicServerKind kind, string address, string userName, string password);

    Task<Folder> AddWithApiKeyAsync(MusicServerKind kind, string address, string apiKey);

    Task SignInAsync(Guid folderId, string password);

    Task<bool> RemoveAsync(Guid folderId);

    void CancelSyncs();

    void ForgetSignIns(IEnumerable<Guid> folderIds);

    Task<MusicServer?> GetServerAsync(Guid folderId);

    Task SyncAsync(Guid folderId, IProgress<ScanProgress>? progress = null, CancellationToken cancellationToken = default);

    Task SyncAllAsync(IProgress<ScanProgress>? progress = null, CancellationToken cancellationToken = default);

    void StartPeriodicSync();

    Task<Uri?> GetStreamUriAsync(Song song);

    Task CheckSongAsync(Song song, CancellationToken cancellationToken = default);

    Task<string?> GetLyricsAsync(Song song, CancellationToken cancellationToken = default);
}
