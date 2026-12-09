using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Nagi.Core.Artwork;
using Nagi.Core.Platform;

namespace Nagi.Core.Playlists;

internal sealed class PlaylistRules(
    IFileSystemService fileSystem,
    IImageProcessor imageProcessor,
    IPathConfiguration pathConfig,
    ILogger logger)
{
    public static string NormalizeName(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException(Resources.Strings.Error_PlaylistNameEmpty, nameof(name));
        return TextNormalizer.Normalize(name) ?? name;
    }

    public static async Task ThrowIfNameTakenAsync(IQueryable<string> otherNames, string name)
    {
        if (await otherNames.AnyAsync(other => other == name).ConfigureAwait(false))
            throw new PlaylistNameTakenException(name);
    }

    public static async Task<string> FindFreeNameAsync(IQueryable<string> takenNames, string name)
    {
        var baseName = NormalizeName(name);
        var candidate = baseName;
        for (var suffix = 2; await takenNames.AnyAsync(taken => taken == candidate).ConfigureAwait(false); suffix++)
            candidate = $"{baseName} ({suffix})";
        return candidate;
    }

    public async Task<(bool Replaced, string? CoverImageUri)> ReplaceCoverAsync(Guid playlistId, string? sourcePath)
    {
        if (string.IsNullOrEmpty(sourcePath))
        {
            DeleteCover(playlistId);
            return (true, null);
        }

        if (!fileSystem.FileExists(sourcePath)) return (false, null);

        var originalBytes = await fileSystem.ReadAllBytesAsync(sourcePath).ConfigureAwait(false);
        var processedBytes = await imageProcessor.ProcessImageBytesAsync(originalBytes).ConfigureAwait(false);
        var savedPath = await ImageStorageHelper.SaveImageBytesAsync(fileSystem, pathConfig.PlaylistImageCachePath,
            playlistId.ToString(), CachedImageKind.Custom, processedBytes).ConfigureAwait(false);
        return (savedPath is not null, savedPath);
    }

    private void DeleteCover(Guid playlistId) =>
        ImageStorageHelper.DeleteImage(fileSystem, pathConfig.PlaylistImageCachePath, playlistId.ToString(), CachedImageKind.Custom);

    public void DeleteCoverOfRemovedPlaylist(Guid playlistId)
    {
        try
        {
            DeleteCover(playlistId);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Failed to delete cached cover for deleted playlist {PlaylistId}.", playlistId);
        }
    }
}
