using Nagi.Core.Platform;

namespace Nagi.Core.Lyrics;

internal static class LyricsStorageHelper
{
    public static async Task SaveAsync(IFileSystemService fileSystem, string path, string content)
    {
        fileSystem.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporaryPath = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            await fileSystem.WriteAllTextAsync(temporaryPath, content).ConfigureAwait(false);
            fileSystem.MoveFile(temporaryPath, path, true);
        }
        finally
        {
            if (fileSystem.FileExists(temporaryPath)) fileSystem.DeleteFile(temporaryPath);
        }
    }
}
