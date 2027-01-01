using System.IO.Enumeration;

namespace Nagi.Core.Platform;

internal static class SafeFileEnumerator
{
    private static readonly HashSet<string> ExcludedDirectoryNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "RECYCLED",
        "RECYCLER",
        "System Volume Information",
        "@eaDir",
        "@Recycle",
        "#recycle",
        ".Trashes",
        ".Trash",
        ".Trash-1000",
        "lost+found",
        ".fseventsd",
        ".Spotlight-V100"
    };

    public static FolderListing ListFolder(string rootPath)
    {
        var files = new List<(string Path, DateTime LastWriteTimeUtc)>();
        var unlistedDirectories = new List<string>();
        if (string.IsNullOrWhiteSpace(rootPath)) return new FolderListing(files, unlistedDirectories);

        var pending = new Stack<string>();
        pending.Push(Path.GetFullPath(rootPath));
        var options = new EnumerationOptions { BufferSize = 16 * 1024, AttributesToSkip = 0, IgnoreInaccessible = false };

        while (pending.TryPop(out var directory))
        {
            try
            {
                var entries = new FileSystemEnumerable<(string Path, bool Directory, DateTime Modified)>(directory,
                    static (ref FileSystemEntry entry) => (entry.ToFullPath(), entry.IsDirectory, entry.LastWriteTimeUtc.UtcDateTime),
                    options)
                {
                    ShouldIncludePredicate = static (ref FileSystemEntry entry) => !entry.IsDirectory ||
                        (!IsExcludedAttributes(entry.Attributes) && !entry.FileName.StartsWith("$") &&
                         !ExcludedDirectoryNames.GetAlternateLookup<ReadOnlySpan<char>>().Contains(entry.FileName))
                };
                foreach (var entry in entries)
                {
                    if (entry.Directory) pending.Push(entry.Path);
                    else files.Add((entry.Path, entry.Modified));
                }
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException)
            {
                unlistedDirectories.Add(directory);
            }
        }

        return new FolderListing(files, unlistedDirectories);
    }

    internal static bool IsExcludedAttributes(FileAttributes attributes)
    {
        if ((attributes & FileAttributes.ReparsePoint) != 0) return true;

        return (attributes & (FileAttributes.Hidden | FileAttributes.System))
               == (FileAttributes.Hidden | FileAttributes.System);
    }
}
