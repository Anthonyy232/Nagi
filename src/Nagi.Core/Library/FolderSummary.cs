using Nagi.Core.Model;

namespace Nagi.Core.Library;

public record FolderSummary(Folder Folder, int SongCount, bool IsFromServer);
