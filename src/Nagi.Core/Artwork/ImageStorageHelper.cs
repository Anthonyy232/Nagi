using Nagi.Core.Model;
using System.Linq.Expressions;
using Nagi.Core.Metadata;
using Nagi.Core.Platform;

namespace Nagi.Core.Artwork;

internal enum CachedImageKind
{
    Fetched,
    Folder,
    Custom
}

public static class ImageStorageHelper
{
    private const string SavedExtension = ".jpg";

    internal static string Suffix(this CachedImageKind kind) => kind switch
    {
        CachedImageKind.Fetched => ".fetched",
        CachedImageKind.Folder => ".local",
        CachedImageKind.Custom => ".custom",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null)
    };

    public static bool IsCustomImage(string? path) => IsOfKind(path, CachedImageKind.Custom);

    internal static bool IsUserOrFolderImage(string? path) =>
        IsCustomImage(path) || IsOfKind(path, CachedImageKind.Folder);

    internal static Expression<Func<Artist, bool>> HasNoUserOrFolderImage()
    {
        var custom = Marker(CachedImageKind.Custom);
        var folder = Marker(CachedImageKind.Folder);
        return artist => artist.LocalImageCachePath == null ||
                         (!artist.LocalImageCachePath.Contains(custom) && !artist.LocalImageCachePath.Contains(folder));
    }

    private static bool IsOfKind(string? path, CachedImageKind kind) =>
        path?.Contains(Marker(kind), StringComparison.OrdinalIgnoreCase) == true;

    private static string Marker(CachedImageKind kind) => kind.Suffix() + ".";

    internal static string? FindImage(IFileSystemService fs, string directory, string baseFileName, CachedImageKind kind) =>
        fs.DirectoryExists(directory) ? ImagePaths(directory, baseFileName, kind).FirstOrDefault(fs.FileExists) : null;

    internal static void DeleteImage(IFileSystemService fs, string directory, string baseFileName, CachedImageKind kind)
    {
        if (!fs.DirectoryExists(directory)) return;
        foreach (var path in ImagePaths(directory, baseFileName, kind).Where(fs.FileExists))
            fs.DeleteFile(path);
    }

    internal static async Task<string?> SaveImageBytesAsync(IFileSystemService fs, string directory,
        string baseFileName, CachedImageKind kind, byte[] imageBytes)
    {
        if (imageBytes.Length == 0) return null;

        return await SaveImageAsync(fs, directory, baseFileName, kind, path => fs.WriteAllBytesAsync(path, imageBytes))
            .ConfigureAwait(false);
    }

    internal static async Task<string> SaveImageAsync(IFileSystemService fs, string directory,
        string baseFileName, CachedImageKind kind, Func<string, Task> write)
    {
        fs.CreateDirectory(directory);

        var destinationPath = Path.Combine(directory, $"{baseFileName}{kind.Suffix()}{SavedExtension}");
        var temporaryPath = $"{destinationPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            await write(temporaryPath).ConfigureAwait(false);
            fs.MoveFile(temporaryPath, destinationPath, true);
            foreach (var path in ImagePaths(directory, baseFileName, kind)
                         .Where(path => path != destinationPath && fs.FileExists(path)))
                fs.DeleteFile(path);
            return destinationPath;
        }
        finally
        {
            if (fs.FileExists(temporaryPath)) fs.DeleteFile(temporaryPath);
        }
    }

    private static IEnumerable<string> ImagePaths(string directory, string baseFileName, CachedImageKind kind) =>
        FileExtensions.ImageFileExtensions.Select(extension =>
            Path.Combine(directory, $"{baseFileName}{kind.Suffix()}{extension}"));
}
