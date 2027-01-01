using System.Collections.ObjectModel;
using Nagi.Core.Library;
using Nagi.Core.Model;
using Nagi.Core.Platform;

namespace Nagi.Core.Metadata;

public class SongFileMetadata
{
    public string FilePath { get; set; } = string.Empty;
    internal string? LocalFileId { get; set; }
    public string Title { get; set; } = string.Empty;
    public IReadOnlyList<string> Artists { get; set; } = [];
    public string? Album { get; set; } = string.Empty;
    public IReadOnlyList<string> AlbumArtists { get; set; } = [];
    public TimeSpan Duration { get; set; }
    public string? CoverArtUri { get; set; }
    public string? LightSwatchId { get; set; }
    public string? DarkSwatchId { get; set; }
    public int? Year { get; set; }
    public IReadOnlyList<string> Genres { get; set; } = [];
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

    public IReadOnlyDictionary<string, string> Tags { get; set; } = ReadOnlyDictionary<string, string>.Empty;

    public IReadOnlyList<string> MusicBrainzArtistIds { get; set; } = [];

    public IReadOnlyList<string> MusicBrainzAlbumArtistIds { get; set; } = [];

    public IReadOnlyList<string?> ArtistSortNames { get; set; } = [];

    public IReadOnlyList<string?> AlbumArtistSortNames { get; set; } = [];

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
        if (AlbumArtists.Count == 0) AlbumArtists = Artists;
        Album = TextNormalizer.Normalize(Album) ?? Model.Album.UnknownAlbumName;
        Genres = SplitNames(Genres, genreSplitCharacters);
    }

    private static IReadOnlyList<string> SplitNames(IReadOnlyList<string> names, string splitCharacters)
    {
        if (names.Count == 0) return names;
        if (names.Count == 1 && names[0].AsSpan().IndexOfAny(splitCharacters) < 0)
        {
            var name = TextNormalizer.Normalize(names[0]);
            if (name is null) return [];
            return name == names[0] ? names : [name];
        }

        var separators = splitCharacters.ToCharArray();
        var parts = separators.Length == 0 ? names : names.SelectMany(name => name.Split(separators));
        return parts.Select(TextNormalizer.Normalize).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static IReadOnlyList<string?> PairSortNames(IReadOnlyList<string?> sortNames, int artistCount) =>
        sortNames.Count == 0 || sortNames.Count == artistCount ? sortNames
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
