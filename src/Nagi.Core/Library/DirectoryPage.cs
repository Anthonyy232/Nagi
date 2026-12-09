using Nagi.Core.Model;

namespace Nagi.Core.Library;

public sealed class DirectoryPage : PagedResult<Song>
{
    public IReadOnlyList<Folder> Folders { get; init; } = [];

    public int FolderCount { get; init; }

    public int SongCount => TotalCount - FolderCount;
}
