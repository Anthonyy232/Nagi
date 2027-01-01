using Nagi.Core.Model;
using System.Security.Cryptography;
using System.Text;
using Nagi.Core.Platform;

namespace Nagi.Core.Lyrics;

internal readonly struct LrcCache(string cacheRoot, string audioIdentity)
{
    private const string OverrideSuffix = ".override.lrc";
    private readonly string _hash = IdentityHash(audioIdentity);

    public static string Identity(Song song) =>
        string.IsNullOrWhiteSpace(song.FilePath) ? song.Id.ToString("N") : song.FilePath;

    public string CachedPath(string? artist, string? album, string? title)
    {
        var sanitizedArtist = FileNameHelper.SanitizeFileName(artist ?? string.Empty, Artist.UnknownArtistName);
        var sanitizedAlbum = FileNameHelper.SanitizeFileName(album ?? string.Empty, Album.UnknownAlbumName);
        var sanitizedTitle = FileNameHelper.SanitizeFileName(title ?? string.Empty, Song.UnknownTitle);

        var descriptivePrefix = $"{sanitizedArtist} - {sanitizedAlbum} - {sanitizedTitle}";
        const int maxPrefixLength = 140;
        if (descriptivePrefix.Length > maxPrefixLength)
            descriptivePrefix = descriptivePrefix[..maxPrefixLength].TrimEnd();

        return Path.Combine(cacheRoot, $"{descriptivePrefix} - {_hash}.lrc");
    }

    public string OverridePath => Path.Combine(cacheRoot, _hash + OverrideSuffix);

    public static bool IsOverride(string path) => path.EndsWith(OverrideSuffix, StringComparison.OrdinalIgnoreCase);

    public static bool Contains(string cacheRoot, string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || string.IsNullOrWhiteSpace(cacheRoot)) return false;

        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(cacheRoot));
        var file = Path.GetFullPath(path);
        return file.Length > root.Length && PathCanonicalizer.IsSameOrInside(file, root);
    }

    public static bool IsStale(string cacheRoot, string path, string audioIdentity)
    {
        if (!Contains(cacheRoot, path)) return false;

        var hash = IdentityHash(audioIdentity);
        var fileName = Path.GetFileName(path);
        return !fileName.EndsWith($" - {hash}.lrc", StringComparison.OrdinalIgnoreCase)
               && !fileName.Equals(hash + OverrideSuffix, StringComparison.OrdinalIgnoreCase);
    }

    private static string IdentityHash(string audioIdentity)
    {
        var normalizedIdentity = PathCanonicalizer.Normalize(audioIdentity);
        if (OperatingSystem.IsWindows()) normalizedIdentity = normalizedIdentity.ToUpperInvariant();
        var size = Encoding.UTF8.GetByteCount(normalizedIdentity);
        Span<byte> bytes = size <= 512 ? stackalloc byte[size] : new byte[size];
        Encoding.UTF8.GetBytes(normalizedIdentity, bytes);
        Span<byte> hash = stackalloc byte[SHA256.HashSizeInBytes];
        SHA256.HashData(bytes, hash);
        return Convert.ToHexString(hash[..12]);
    }
}
