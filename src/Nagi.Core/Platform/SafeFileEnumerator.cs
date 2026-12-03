using System.IO.Enumeration;

namespace Nagi.Core.Platform;

/// <summary>
///     Enumerates files without allowing an inaccessible directory, transient filesystem error,
///     or directory reparse-point cycle to abort or hang the whole traversal.
/// </summary>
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

    public static IEnumerable<string> EnumerateFiles(string rootPath, string searchPattern, SearchOption searchOption) =>
        Enumerate(rootPath, searchPattern, searchOption, []).Select(file => file.Path);

    public static FolderListing ListFolder(string rootPath)
    {
        var unlistedDirectories = new List<string>();
        var files = Enumerate(rootPath, "*", SearchOption.AllDirectories, unlistedDirectories).ToList();
        return new FolderListing(files, unlistedDirectories);
    }

    private static IEnumerable<(string Path, DateTime LastWriteTimeUtc)> Enumerate(string rootPath, string searchPattern,
        SearchOption searchOption, ICollection<string> unlistedDirectories)
    {
        if (string.IsNullOrWhiteSpace(rootPath)) yield break;

        var expression = FileSystemName.TranslateWin32Expression(searchPattern);
        var pending = new Stack<DirectoryInfo>();
        pending.Push(new DirectoryInfo(rootPath));

        while (pending.Count > 0)
        {
            var directory = pending.Pop();
            // Files and subdirectories in one listing: each costs a round trip on a network share.
            foreach (var entry in EnumerateSafely(directory, unlistedDirectories))
            {
                if (entry is DirectoryInfo child)
                {
                    if (searchOption == SearchOption.AllDirectories && !IsExcludedDirectory(child)) pending.Push(child);
                    continue;
                }

                if (!FileSystemName.MatchesWin32Expression(expression, entry.Name)) continue;

                string path;
                DateTime lastWriteTimeUtc;
                try
                {
                    path = entry.FullName;
                    lastWriteTimeUtc = entry.LastWriteTimeUtc;
                }
                catch (Exception ex) when (IsRecoverableFileSystemException(ex))
                {
                    continue;
                }

                yield return (path, lastWriteTimeUtc);
            }
        }
    }

    internal static bool IsExcludedDirectory(DirectoryInfo directory)
    {
        if (ExcludedDirectoryNames.Contains(directory.Name)) return true;
        if (directory.Name.StartsWith('$')) return true;

        try
        {
            return IsExcludedAttributes(directory.Attributes);
        }
        catch (Exception ex) when (IsRecoverableFileSystemException(ex))
        {
            // If a child cannot be classified safely, skip it for this scan. Treating an
            // unreadable reparse point as ordinary could reintroduce a traversal cycle.
            return true;
        }
    }

    internal static bool IsExcludedAttributes(FileAttributes attributes)
    {
        // Following junctions/symbolic links makes ancestor cycles possible. The selected root may
        // itself be a link, but nested links are deliberately skipped during traversal.
        if ((attributes & FileAttributes.ReparsePoint) != 0) return true;

        // Hidden alone is allowed for user-hidden music. Hidden + System is a strong OS-directory signal.
        return (attributes & (FileAttributes.Hidden | FileAttributes.System))
               == (FileAttributes.Hidden | FileAttributes.System);
    }

    private static IEnumerable<FileSystemInfo> EnumerateSafely(DirectoryInfo directory, ICollection<string> unlistedDirectories)
    {
        IEnumerator<FileSystemInfo> enumerator;
        try
        {
            enumerator = directory.EnumerateFileSystemInfos().GetEnumerator();
        }
        catch (Exception ex) when (IsRecoverableFileSystemException(ex))
        {
            unlistedDirectories.Add(directory.FullName);
            yield break;
        }

        using (enumerator)
        {
            while (true)
            {
                bool hasNext;
                try
                {
                    hasNext = enumerator.MoveNext();
                }
                catch (Exception ex) when (IsRecoverableFileSystemException(ex))
                {
                    // An iterator that throws is not guaranteed to advance. Stop this directory
                    // instead of retrying the same failing MoveNext forever.
                    unlistedDirectories.Add(directory.FullName);
                    yield break;
                }

                if (!hasNext) yield break;
                yield return enumerator.Current;
            }
        }
    }

    private static bool IsRecoverableFileSystemException(Exception exception) =>
        exception is UnauthorizedAccessException
            or IOException
            or System.Security.SecurityException;
}
