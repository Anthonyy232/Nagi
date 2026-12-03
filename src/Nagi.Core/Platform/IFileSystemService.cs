namespace Nagi.Core.Platform;

/// <summary>
///     File system access, behind an interface so that tests can fake the disk. Pure path manipulation uses
///     <see cref="Path" /> directly.
/// </summary>
public interface IFileSystemService
{
    bool DirectoryExists(string path);
    void CreateDirectory(string path);
    void DeleteDirectory(string path, bool recursive);
    IEnumerable<string> EnumerateDirectories(string path);
    void MoveDirectory(string sourceDirName, string destDirName);
    IEnumerable<string> EnumerateFiles(string path, string searchPattern, SearchOption searchOption);
    /// <param name="unlistedDirectories">Gets the directories that couldn't be listed, or only in part.</param>
    IEnumerable<(string Path, DateTime LastWriteTimeUtc)> EnumerateFilesWithLastWriteTime(string path, string searchPattern,
        SearchOption searchOption, ICollection<string> unlistedDirectories);
    string[] GetFiles(string path, string searchPattern);
    Task WriteAllBytesAsync(string path, byte[] bytes);
    Task WriteAllTextAsync(string path, string contents);
    Task<string> ReadAllTextAsync(string path);
    Task<byte[]> ReadAllBytesAsync(string path);
    Stream OpenRead(string path);
    Stream CreateFile(string path);

    bool FileExists(string path);
    void DeleteFile(string path);
    void MoveFile(string sourceFileName, string destFileName, bool overwrite);
    DateTime GetLastWriteTimeUtc(string path);
    FileInfo GetFileInfo(string path);
    bool IsHiddenOrSystemFile(string path);

    /// <summary>
    ///     Canonicalizes a folder/file path. Resolves mapped network drives to their UNC backing
    ///     path when possible, applies Unicode NFC, normalizes separators, uppercases the drive
    ///     letter, and trims trailing separators. Intended to produce a stable identity for a path
    ///     so that semantically identical paths compare equal.
    /// </summary>
    string NormalizePath(string path);

    /// <summary>
    ///     Returns true if the path's root resolves to a network drive (UNC or a mapped network drive).
    /// </summary>
    bool IsNetworkPath(string path);
}
