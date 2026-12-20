using System.Collections.Frozen;

namespace Nagi.Core.Metadata;

public static class FileExtensions
{
    private static readonly HashSet<string> Music = new(new[]
    {
        ".aa", ".aac", ".aiff", ".ape", ".dsf", ".flac",
        ".m4a", ".m4b", ".mp3", ".mpc", ".mpp", ".ogg",
        ".oga", ".opus", ".wav", ".wma", ".wv", ".webm",
        ".asf", ".mp4", ".m4v",
        ".mpeg", ".mpg", ".mpe"
    }, StringComparer.OrdinalIgnoreCase);

    private static readonly HashSet<string> Images = new(new[]
    {
        ".jpg", ".jpeg", ".png", ".bmp", ".gif", ".tiff", ".tif", ".ico"
    }, StringComparer.OrdinalIgnoreCase);

    public static IReadOnlySet<string> MusicFileExtensions => Music;
    public static IReadOnlySet<string> ImageFileExtensions => Images;

    public static bool IsMusicFile(string path) =>
        Music.GetAlternateLookup<ReadOnlySpan<char>>().Contains(Path.GetExtension(path.AsSpan()));

    public static bool IsImageFile(string path) =>
        Images.GetAlternateLookup<ReadOnlySpan<char>>().Contains(Path.GetExtension(path.AsSpan()));

    private static readonly FrozenDictionary<string, int> CoverArtPriorities =
        new Dictionary<string, int>
        {
            ["cover"] = 0,
            ["folder"] = 1,
            ["front"] = 2,
            ["album"] = 3
        }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

    public const string ArtistImageFileName = "artist";

    public static int GetCoverArtPriority(string fileNameWithoutExt) =>
        CoverArtPriorities.GetValueOrDefault(fileNameWithoutExt, int.MaxValue);
}
