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
                    if (!IsExcludedDirectory(child)) pending.Push(child);
                    continue;
                }

                try
                {
                    files.Add((entry.FullName, entry.LastWriteTimeUtc));
                }
                catch (Exception ex) when (IsRecoverableFileSystemException(ex))
                {
                    // Gone since the listing.
                }
            }
        }

        return new FolderListing(files, unlistedDirectories);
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
            // An unreadable reparse point taken as ordinary could form a cycle.
            return true;
        }
    }

    internal static bool IsExcludedAttributes(FileAttributes attributes)
    {
        // Nested links could form cycles; only the chosen root may be one.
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
                    // A throwing iterator may not advance.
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
