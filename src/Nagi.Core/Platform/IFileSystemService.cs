namespace Nagi.Core.Platform;

public interface IFileSystemService
{
    bool DirectoryExists(string path);
    void CreateDirectory(string path);
    void DeleteDirectory(string path, bool recursive);
    IEnumerable<string> EnumerateDirectories(string path);
    void MoveDirectory(string sourceDirName, string destDirName);
    FolderListing ListFolder(string path);
    string? GetLocalFileId(string path);
    IEnumerable<string> EnumerateFiles(string path, string searchPattern);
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

    string NormalizePath(string path);

    bool IsNetworkPath(string path);
}
