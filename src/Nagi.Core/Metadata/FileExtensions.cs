using System.Collections.Frozen;

namespace Nagi.Core.Metadata;

public static class FileExtensions
{
    public static readonly IReadOnlySet<string> MusicFileExtensions = new HashSet<string>(new[]
    {
        ".aa", ".aac", ".aiff", ".ape", ".dsf", ".flac",
        ".m4a", ".m4b", ".mp3", ".mpc", ".mpp", ".ogg",
        ".oga", ".opus", ".wav", ".wma", ".wv", ".webm",
        ".asf", ".mp4", ".m4v",
        ".mpeg", ".mpg", ".mpe"
    }, StringComparer.OrdinalIgnoreCase);

    public static readonly IReadOnlySet<string> ImageFileExtensions = new HashSet<string>(new[]
    {
        ".jpg", ".jpeg", ".png", ".bmp", ".gif", ".tiff", ".tif", ".ico"
    }, StringComparer.OrdinalIgnoreCase);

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
