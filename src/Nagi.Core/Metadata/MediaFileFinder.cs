using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using Nagi.Core.Artwork;
using Nagi.Core.Platform;

namespace Nagi.Core.Metadata;

/// <summary>
///     Finds the files beside a song on disk: folder cover art, sidecar lyrics and artist images. It lists each directory and
///     stores each cover file once, so a pass over many songs is cheap; each pass makes its own, as files change between passes.
/// </summary>
public sealed class MediaFileFinder(IFileSystemService fileSystem, ILogger logger)
{
    private static readonly string[] LyricsExtensions = [".lrc", ".ttml", ".txt"];
    private readonly ConcurrentDictionary<string, Lazy<DirectoryFiles?>> _directories = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, Lazy<Task<(string? Uri, string? LightSwatchId, string? DarkSwatchId)?>>> _savedCoverArt =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, byte> _failedCoverArtReads = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    ///     Takes the files a walk of <paramref name="rootPath" /> found as the listings of their directories, so they aren't
    ///     listed again. The <paramref name="unlistedDirectories" /> the walk couldn't list in full are listed when asked.
    /// </summary>
    public void AddListings(string rootPath, IEnumerable<string> files, IEnumerable<string> unlistedDirectories)
    {
        var normalizedRoot = PathCanonicalizer.NormalizeDirectoryPath(rootPath);
        foreach (var directory in files.GroupBy(Path.GetDirectoryName, StringComparer.OrdinalIgnoreCase))
        {
            var listing = Files(directory.ToArray());
            _directories[directory.Key!] = new Lazy<DirectoryFiles?>(() => listing);
            AddEmptyParents(directory.Key!);
        }

        foreach (var directory in unlistedDirectories) _directories.TryRemove(Path.TrimEndingDirectorySeparator(directory), out _);

        // The walk went through every directory between a file and the root, so one not seen has no files.
        void AddEmptyParents(string directory)
        {
            while (!PathCanonicalizer.NormalizeDirectoryPath(directory).Equals(normalizedRoot, StringComparison.OrdinalIgnoreCase) &&
                   Path.GetDirectoryName(directory) is { Length: > 0 } parent &&
                   _directories.TryAdd(parent, new Lazy<DirectoryFiles?>(() => DirectoryFiles.Empty)))
                directory = parent;
        }
    }

    /// <summary>
    ///     The cover art (cover.jpg, folder.png and the like) nearest the song: in its directory, else in the
    ///     directories above it up to and including <paramref name="rootPath" />.
    /// </summary>
    public string? FindCoverArt(string songFilePath, string? rootPath)
    {
        var normalizedRoot = rootPath is null ? null : PathCanonicalizer.NormalizeDirectoryPath(rootPath);
        var directory = Path.GetDirectoryName(songFilePath);
        while (!string.IsNullOrEmpty(directory))
        {
            var coverArt = Listing(directory)?.CoverArt.Value;
            if (coverArt is not null) return coverArt;
            if (normalizedRoot is not null &&
                PathCanonicalizer.NormalizeDirectoryPath(directory).Equals(normalizedRoot, StringComparison.OrdinalIgnoreCase))
                return null;

            directory = Path.GetDirectoryName(directory);
        }

        return null;
    }

    /// <summary>
    ///     Stores the image file as a cached cover with its theme colours, or returns nothing when it can't be read.
    /// </summary>
    public async Task<(string? Uri, string? LightSwatchId, string? DarkSwatchId)> SaveCoverArtAsync(string coverArtPath,
        IImageProcessor imageProcessor)
    {
        var save = _savedCoverArt.GetOrAdd(coverArtPath, path => new Lazy<Task<(string?, string?, string?)?>>(
            () => ReadAndSaveCoverArtAsync(path, imageProcessor)));
        var cover = await save.Value.ConfigureAwait(false);
        // A failed read is tried once more, by the next song, for a share that stalls for a moment; an empty or broken
        // image isn't.
        if (cover is null && _failedCoverArtReads.TryAdd(coverArtPath, 0))
            _savedCoverArt.TryRemove(KeyValuePair.Create(coverArtPath, save));
        return cover ?? default;
    }

    private async Task<(string? Uri, string? LightSwatchId, string? DarkSwatchId)?> ReadAndSaveCoverArtAsync(string coverArtPath,
        IImageProcessor imageProcessor)
    {
        byte[] imageBytes;
        try
        {
            imageBytes = await fileSystem.ReadAllBytesAsync(coverArtPath).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to read cover art file {CoverArtPath}.", coverArtPath);
            return null;
        }

        if (imageBytes.Length == 0) return default((string?, string?, string?));
        try
        {
            return await imageProcessor.SaveCoverArtAndExtractColorsAsync(imageBytes).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to process cover art file {CoverArtPath}.", coverArtPath);
            return default((string?, string?, string?));
        }
    }

    /// <summary>
    ///     The .lrc file, else the .ttml file, else the .txt file, beside the song with the song's file name.
    /// </summary>
    public string? FindSidecarLyrics(string songFilePath)
    {
        var directory = Path.GetDirectoryName(songFilePath);
        if (string.IsNullOrEmpty(directory)) return null;

        return Listing(directory)?.LyricsByName.GetValueOrDefault(Path.GetFileNameWithoutExtension(songFilePath));
    }

    /// <summary>The image named "artist" in the directory, if it has one.</summary>
    public string? FindArtistImage(string directory) => Listing(directory)?.ArtistImage;

    private DirectoryFiles? Listing(string directory)
    {
        var listing = _directories.GetOrAdd(directory, path => new Lazy<DirectoryFiles?>(() => List(path)));
        // Not kept, so a share that stalls for a moment is listed again for the next song.
        if (listing.Value is null) _directories.TryRemove(KeyValuePair.Create(directory, listing));
        return listing.Value;
    }

    private DirectoryFiles? List(string directory)
    {
        string[] files;
        try
        {
            files = fileSystem.GetFiles(directory, "*.*");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogDebug(ex, "Failed to list the files in '{Directory}'.", directory);
            return null;
        }

        return Files(files);
    }

    private DirectoryFiles Files(string[] files) => new(CoverArt(files), ArtistImage(files), LyricsByName(files));

    private Lazy<string?> CoverArt(string[] files)
    {
        var candidates = files
            .Where(path => FileExtensions.ImageFileExtensions.Contains(Path.GetExtension(path)))
            .Select(path => (Path: path, Priority: FileExtensions.GetCoverArtPriority(Path.GetFileNameWithoutExtension(path))))
            .Where(candidate => candidate.Priority < int.MaxValue)
            .OrderBy(candidate => candidate.Priority)
            .Select(candidate => candidate.Path)
            .ToArray();
        // A file-system round trip each, so only once a song asks for this directory's cover.
        return new Lazy<string?>(() => candidates.FirstOrDefault(path => !fileSystem.IsHiddenOrSystemFile(path)));
    }

    private static string? ArtistImage(string[] files) =>
        files.FirstOrDefault(path =>
            FileExtensions.ImageFileExtensions.Contains(Path.GetExtension(path)) &&
            Path.GetFileNameWithoutExtension(path).Equals(FileExtensions.ArtistImageFileName, StringComparison.OrdinalIgnoreCase));

    private static Dictionary<string, string> LyricsByName(string[] files)
    {
        var lyrics = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var extension in LyricsExtensions)
        {
            foreach (var path in files.Where(path => Path.GetExtension(path).Equals(extension, StringComparison.OrdinalIgnoreCase)))
                lyrics.TryAdd(Path.GetFileNameWithoutExtension(path), path);
        }

        return lyrics;
    }

    private sealed record DirectoryFiles(Lazy<string?> CoverArt, string? ArtistImage, Dictionary<string, string> LyricsByName)
    {
        public static readonly DirectoryFiles Empty = new(new Lazy<string?>(() => null), null, []);
    }
}
