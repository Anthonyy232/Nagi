using Nagi.Core.Library;
using Nagi.Core.Model;
using Nagi.Core.Platform;

namespace Nagi.Core.Metadata;

public class SongFileMetadata
{
    public string FilePath { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public List<string> Artists { get; set; } = new();
    public string? Album { get; set; } = string.Empty;
    public List<string> AlbumArtists { get; set; } = new();
    public TimeSpan Duration { get; set; }
    public string? CoverArtUri { get; set; }
    public string? LightSwatchId { get; set; }
    public string? DarkSwatchId { get; set; }
    public int? Year { get; set; }
    public List<string> Genres { get; set; } = new();
    public int? TrackNumber { get; set; }
    public int? TrackCount { get; set; }
    public int? DiscNumber { get; set; }
    public int? DiscCount { get; set; }
    public int? SampleRate { get; set; }
    public int? Bitrate { get; set; }
    public int? Channels { get; set; }
    public DateTime? FileCreatedDate { get; set; }
    public DateTime? FileModifiedDate { get; set; }
    public string? Lyrics { get; set; }
    public string? LrcFilePath { get; set; }
    public double? Bpm { get; set; }
    public double? ReplayGainTrackGain { get; set; }
    public double? ReplayGainTrackPeak { get; set; }
    public string? Composer { get; set; }
    public ExtractionFailure? Failure { get; set; }
    public string? Grouping { get; set; }
    public string? Copyright { get; set; }
    public string? Comment { get; set; }
    public string? Conductor { get; set; }
    public string? MusicBrainzTrackId { get; set; }
    public string? MusicBrainzReleaseId { get; set; }
    public string? MusicBrainzReleaseGroupId { get; set; }

    public Dictionary<string, string> Tags { get; set; } = new();

    public List<string> MusicBrainzArtistIds { get; set; } = new();

    public List<string> MusicBrainzAlbumArtistIds { get; set; } = new();

    public List<string?> ArtistSortNames { get; set; } = new();

    public List<string?> AlbumArtistSortNames { get; set; } = new();

    public string? SortTitle { get; set; }
    public string? AlbumSortTitle { get; set; }

    internal void NormalizeTags(string artistSplitCharacters, string genreSplitCharacters)
    {
        Title = TextNormalizer.Normalize(Title) ?? Song.UnknownTitle;
        Artists = SplitNames(Artists, artistSplitCharacters);
        ArtistSortNames = Artists.Count == 0 ? [] : PairSortNames(ArtistSortNames, Artists.Count);
        if (Artists.Count == 0) Artists = [Artist.UnknownArtistName];
        AlbumArtists = SplitNames(AlbumArtists, artistSplitCharacters);
        AlbumArtistSortNames = AlbumArtists.Count == 0 ? [] : PairSortNames(AlbumArtistSortNames, AlbumArtists.Count);
        if (AlbumArtists.Count == 0) AlbumArtists = [.. Artists];
        Album = TextNormalizer.Normalize(Album) ?? Model.Album.UnknownAlbumName;
        Genres = SplitNames(Genres, genreSplitCharacters);
    }

    private static List<string> SplitNames(IEnumerable<string> names, string splitCharacters) =>
        // Split with no separators would split on whitespace.
        names.SelectMany(name => splitCharacters.Length > 0 ? name.Split([.. splitCharacters]) : [name])
            .Select(TextNormalizer.Normalize)
            .OfType<string>()
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    private static List<string?> PairSortNames(List<string?> sortNames, int artistCount) =>
        sortNames.Count == artistCount ? sortNames
        : sortNames.Count == 1 ? [sortNames[0], .. Enumerable.Repeat<string?>(null, artistCount - 1)]
        : [];
}

public enum ExtractionFailure
{
    UnsupportedFormat,

    Timeout,

    FileAccess,

    AccessDenied,
    Unexpected
}
