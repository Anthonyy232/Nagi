using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using Nagi.Core.Artwork;
using Nagi.Core.Platform;

namespace Nagi.Core.Metadata;

public sealed class MediaFileFinder(IFileSystemService fileSystem, ILogger logger)
{
    private static readonly string[] LyricsExtensions = [".lrc", ".ttml", ".txt"];
    private readonly ConcurrentDictionary<string, Lazy<DirectoryFiles?>> _directories = new(PathCanonicalizer.Comparer);
    private readonly ConcurrentDictionary<string, Lazy<Task<(string? Uri, string? LightSwatchId, string? DarkSwatchId)>>> _savedCoverArt =
        new(PathCanonicalizer.Comparer);
    private HashSet<string>? _cachedLyrics;
    private string? _listedRoot;
    private IReadOnlyList<string> _unlistedDirectories = [];

    internal bool MayHaveCachedLyrics => _cachedLyrics is not { Count: 0 };
    internal bool MayHaveCoverArt { get; private set; } = true;
    internal bool MayHaveLyrics { get; private set; } = true;
    internal bool MayHaveArtistImages { get; private set; } = true;

    internal void ListCachedLyrics(string cacheRoot, int filesToImport)
    {
        var paths = new HashSet<string>(PathCanonicalizer.Comparer);
        try
        {
            var limit = Math.Min(filesToImport, 4096);
            foreach (var path in fileSystem.EnumerateFiles(cacheRoot, "*.lrc"))
            {
                if (paths.Count == limit) return;
                paths.Add(path);
            }
            _cachedLyrics = paths;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogDebug(ex, "Failed to list cached lyrics in '{Directory}'.", cacheRoot);
        }
    }

    internal bool CachedLyricsExist(string path) =>
        (_cachedLyrics is null || _cachedLyrics.Contains(path)) && fileSystem.FileExists(path);

    internal void AddListings(string rootPath, FolderListing walk)
    {
        _listedRoot = PathCanonicalizer.NormalizeDirectoryPath(rootPath);
        _unlistedDirectories = walk.UnlistedDirectories.Select(PathCanonicalizer.NormalizeDirectoryPath).ToArray();
        MayHaveCoverArt = MayHaveLyrics = MayHaveArtistImages = _unlistedDirectories.Count > 0;
        var byDirectory = new Dictionary<string, List<string>>(PathCanonicalizer.Comparer);
        foreach (var (path, _) in walk.Files)
        {
            if (FileExtensions.IsImageFile(path))
            {
                var name = Path.GetFileNameWithoutExtension(path);
                if (FileExtensions.GetCoverArtPriority(name) < int.MaxValue)
                    MayHaveCoverArt = true;
                else if (name.Equals(FileExtensions.ArtistImageFileName, StringComparison.OrdinalIgnoreCase))
                    MayHaveArtistImages = true;
                else
                    continue;
            }
            else if (LyricsPriority(path) < int.MaxValue)
            {
                MayHaveLyrics = true;
            }
            else
            {
                continue;
            }

            var directory = Path.GetDirectoryName(path)!;
            if (!byDirectory.TryGetValue(directory, out var files))
                byDirectory[directory] = files = [];
            files.Add(path);
        }

        foreach (var (directory, files) in byDirectory)
            _directories[directory] = new Lazy<DirectoryFiles?>(() => new DirectoryFiles(files, fileSystem));
        foreach (var directory in _unlistedDirectories) _directories.TryRemove(directory, out _);
    }

    private static int LyricsPriority(string path)
    {
        var extension = Path.GetExtension(path.AsSpan());
        for (var i = 0; i < LyricsExtensions.Length; i++)
            if (extension.Equals(LyricsExtensions[i], StringComparison.OrdinalIgnoreCase)) return i;
        return int.MaxValue;
    }

    internal string? FindCoverArt(string songFilePath, string? rootPath)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(songFilePath).AsSpan());
        var normalizedRoot = rootPath is null ? null : Path.TrimEndingDirectorySeparator(Path.GetFullPath(rootPath));
        if (normalizedRoot is not null && !PathCanonicalizer.IsSameOrInside(directory, normalizedRoot)) return null;
        if (!MayHaveCoverArt && _listedRoot is not null && _listedRoot.Equals(normalizedRoot, PathCanonicalizer.Comparison))
            return null;
        while (!directory.IsEmpty)
        {
            var coverArt = Listing(directory)?.CoverArt.Value;
            if (coverArt is not null) return coverArt;
            if (normalizedRoot is not null && directory.Equals(normalizedRoot, PathCanonicalizer.Comparison)) return null;

            directory = Path.GetDirectoryName(directory);
        }

        return null;
    }

    internal Task<(string? Uri, string? LightSwatchId, string? DarkSwatchId)> SaveCoverArtAsync(string coverArtPath,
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

    internal string? FindSidecarLyrics(string songFilePath)
    {
        if (!MayHaveLyrics && _listedRoot is not null && PathCanonicalizer.IsSameOrInside(songFilePath, _listedRoot)) return null;
        var path = PathCanonicalizer.NormalizeDirectoryPath(songFilePath).AsSpan();
        var directory = Path.GetDirectoryName(path);
        if (directory.IsEmpty || Listing(directory) is not { } files) return null;
        return files.LyricsByName.GetAlternateLookup<ReadOnlySpan<char>>()
            .TryGetValue(Path.GetFileNameWithoutExtension(path), out var sidecar) ? sidecar : null;
    }

    internal string? FindArtistImage(string directory) => Listing(directory)?.ArtistImage;

    private DirectoryFiles? Listing(ReadOnlySpan<char> directory)
    {
        if (!_directories.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(directory, out var key, out var listing))
        {
            if (WasListed(directory)) return null;
            key = directory.ToString();
            listing = _directories.GetOrAdd(key, path => new Lazy<DirectoryFiles?>(() => ReadDirectory(path)));
        }
        if (listing.Value is null) _directories.TryRemove(KeyValuePair.Create(key, listing));
        return listing.Value;
    }

    private bool WasListed(ReadOnlySpan<char> directory)
    {
        if (_listedRoot is null || !PathCanonicalizer.IsSameOrInside(directory, _listedRoot)) return false;
        foreach (var path in _unlistedDirectories)
            if (PathCanonicalizer.IsSameOrInside(directory, path)) return false;
        return true;
    }

    private DirectoryFiles? ReadDirectory(string path)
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
    }

    private sealed class DirectoryFiles(IReadOnlyList<string> files, IFileSystemService fileSystem)
    {
        public Lazy<string?> CoverArt { get; } = new(() => ByPriority(files.Where(FileExtensions.IsImageFile),
                path => FileExtensions.GetCoverArtPriority(Path.GetFileNameWithoutExtension(path)))
            .FirstOrDefault(path => !fileSystem.IsHiddenOrSystemFile(path)));

        public string? ArtistImage { get; } = files.Where(path => FileExtensions.IsImageFile(path) &&
            Path.GetFileNameWithoutExtension(path).Equals(FileExtensions.ArtistImageFileName, StringComparison.OrdinalIgnoreCase))
            .Min(StringComparer.Ordinal);

        public Dictionary<string, string> LyricsByName { get; } = IndexLyrics(files);

        private static IEnumerable<string> ByPriority(IEnumerable<string> paths, Func<string, int> priority) =>
            paths.Select(path => (Path: path, Priority: priority(path)))
                .Where(candidate => candidate.Priority < int.MaxValue)
                .OrderBy(candidate => candidate.Priority)
                .ThenBy(candidate => candidate.Path, StringComparer.Ordinal)
                .Select(candidate => candidate.Path);

        private static Dictionary<string, string> IndexLyrics(IReadOnlyList<string> paths)
        {
            var lyrics = new Dictionary<string, string>(PathCanonicalizer.Comparer);
            foreach (var path in ByPriority(paths, LyricsPriority))
                lyrics.TryAdd(Path.GetFileNameWithoutExtension(path), path);
            return lyrics;
        }
    }
}
