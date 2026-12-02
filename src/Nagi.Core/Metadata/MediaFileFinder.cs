using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using Nagi.Core.Artwork;
using Nagi.Core.Platform;

namespace Nagi.Core.Metadata;

/// <summary>
///     Finds the files beside a song on disk: folder cover art, sidecar lyrics and artist images. Lists each directory and
///     stores each cover file once; one per pass, as files change between passes.
/// </summary>
public sealed class MediaFileFinder(IFileSystemService fileSystem, ILogger logger)
{
    private static readonly string[] LyricsExtensions = [".lrc", ".ttml", ".txt"];
    private readonly ConcurrentDictionary<string, Lazy<DirectoryFiles?>> _directories = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, Lazy<Task<(string? Uri, string? LightSwatchId, string? DarkSwatchId)>>> _savedCoverArt =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    ///     Takes the files a walk of <paramref name="rootPath" /> found as the listings of their directories. The
    ///     <paramref name="unlistedDirectories" /> it couldn't list in full are listed when asked.
    /// </summary>
    public void AddListings(string rootPath, IEnumerable<string> files, IEnumerable<string> unlistedDirectories)
    {
        var normalizedRoot = PathCanonicalizer.NormalizeDirectoryPath(rootPath);
        foreach (var directory in files.GroupBy(Path.GetDirectoryName, StringComparer.OrdinalIgnoreCase))
        {
            var listing = new DirectoryFiles(directory.ToArray(), fileSystem);
            _directories[directory.Key!] = new Lazy<DirectoryFiles?>(() => listing);

            // The walk went through every directory between a file and the root, so one not seen has no files.
            var parent = Path.GetDirectoryName(directory.Key);
            while (parent is not null && PathCanonicalizer.IsSameOrInside(parent, normalizedRoot) &&
                   _directories.TryAdd(parent, new Lazy<DirectoryFiles?>(() => new DirectoryFiles([], fileSystem))))
                parent = Path.GetDirectoryName(parent);
        }

        foreach (var directory in unlistedDirectories) _directories.TryRemove(Path.TrimEndingDirectorySeparator(directory), out _);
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
    ///     Stores the image file as a cached cover with its theme colours, or returns nothing when it can't be read. Each
    ///     file is tried once per pass.
    /// </summary>
    public Task<(string? Uri, string? LightSwatchId, string? DarkSwatchId)> SaveCoverArtAsync(string coverArtPath,
        IImageProcessor imageProcessor) =>
        _savedCoverArt.GetOrAdd(coverArtPath, path => new Lazy<Task<(string?, string?, string?)>>(async () =>
        {
            try
            {
                var imageBytes = await fileSystem.ReadAllBytesAsync(path).ConfigureAwait(false);
                if (imageBytes.Length > 0) return await imageProcessor.SaveCoverArtAndExtractColorsAsync(imageBytes).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Failed to process cover art file {CoverArtPath}.", path);
            }

            return default;
        })).Value;

    /// <summary>
    ///     The .lrc file, else the .ttml file, else the .txt file, beside the song with the song's file name.
    /// </summary>
    public string? FindSidecarLyrics(string songFilePath) =>
        Path.GetDirectoryName(songFilePath) is { Length: > 0 } directory
            ? Listing(directory)?.LyricsByName.GetValueOrDefault(Path.GetFileNameWithoutExtension(songFilePath))
            : null;

    /// <summary>The image named "artist" in the directory, if it has one.</summary>
    public string? FindArtistImage(string directory) => Listing(directory)?.ArtistImage;

    private DirectoryFiles? Listing(string directory)
    {
        var listing = _directories.GetOrAdd(directory, path => new Lazy<DirectoryFiles?>(() =>
        {
            try
            {
                return new DirectoryFiles(fileSystem.GetFiles(path, "*.*"), fileSystem);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                logger.LogDebug(ex, "Failed to list the files in '{Directory}'.", path);
                return null;
            }
        }));
        // Not kept, so a share that stalls for a moment is listed again for the next song.
        if (listing.Value is null) _directories.TryRemove(KeyValuePair.Create(directory, listing));
        return listing.Value;
    }

    private sealed class DirectoryFiles(string[] files, IFileSystemService fileSystem)
    {
        public Lazy<string?> CoverArt { get; } = CoverArtOf(files, fileSystem);

        public string? ArtistImage { get; } = files.FirstOrDefault(path => IsImage(path) &&
            Path.GetFileNameWithoutExtension(path).Equals(FileExtensions.ArtistImageFileName, StringComparison.OrdinalIgnoreCase));

        public Dictionary<string, string> LyricsByName { get; } = LyricsExtensions
            .SelectMany(extension => files.Where(path => Path.GetExtension(path).Equals(extension, StringComparison.OrdinalIgnoreCase)))
            .DistinctBy(Path.GetFileNameWithoutExtension, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(path => Path.GetFileNameWithoutExtension(path), StringComparer.OrdinalIgnoreCase);

        private static Lazy<string?> CoverArtOf(string[] files, IFileSystemService fileSystem)
        {
            var candidates = files
                .Where(IsImage)
                .Select(path => (Path: path, Priority: FileExtensions.GetCoverArtPriority(Path.GetFileNameWithoutExtension(path))))
                .Where(candidate => candidate.Priority < int.MaxValue)
                .OrderBy(candidate => candidate.Priority)
                .Select(candidate => candidate.Path)
                .ToArray();
            // A file-system round trip each, so only once a song asks for this directory's cover.
            return new Lazy<string?>(() => candidates.FirstOrDefault(path => !fileSystem.IsHiddenOrSystemFile(path)));
        }

        private static bool IsImage(string path) => FileExtensions.ImageFileExtensions.Contains(Path.GetExtension(path));
    }
}
