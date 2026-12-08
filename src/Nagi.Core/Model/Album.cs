using System.ComponentModel.DataAnnotations;

namespace Nagi.Core.Model;

public class Album
{
    public static string UnknownAlbumName { get; } = string.Format(Resources.Strings.Format_Unknown, Resources.Strings.Label_Album);
    [Key] public Guid Id { get; set; } = Guid.NewGuid();

    [Required][MaxLength(500)] public string Title { get; set; } = UnknownAlbumName;

    [Required]
    [MaxLength(500)]
    public string SortTitle { get; set; } = string.Empty;

    /// <summary>The album's sort tag as a sort key, or null when it has none; <see cref="SortTitle"/> follows it.</summary>
    [MaxLength(500)]
    public string? TaggedSortTitle { get; set; }

    public int? Year { get; set; }

    [MaxLength(2000)] public string? CoverArtUri { get; set; }

    /// <summary>Null: still to look up online, or the last lookup failed.</summary>
    public DateTime? CoverArtLastCheckedUtc { get; set; }

    public virtual ICollection<AlbumArtist> AlbumArtists { get; set; } = new List<AlbumArtist>();
    public virtual ICollection<Song> Songs { get; set; } = new List<Song>();

    /// <summary>Joined by the localised <see cref="Artist.ArtistSeparator"/>.</summary>
    [MaxLength(Artist.MaxCreditLength)]
    public string ArtistName { get; set; } = Artist.UnknownArtistName;

    [MaxLength(500)]
    public string PrimaryArtistName { get; set; } = Artist.UnknownArtistName;

    [Required]
    [MaxLength(500)]
    public string PrimaryArtistSortName { get; set; } = string.Empty;

    public void SyncDenormalizedFields()
    {
        SortTitle = TaggedSortTitle ?? SortKeyHelper.Normalize(Title);

        // Common case during scans.
        if (AlbumArtists.Count == 1 && AlbumArtists.First().Artist?.Name is { Length: > 0 } name)
        {
            (ArtistName, PrimaryArtistName, PrimaryArtistSortName) = (name, name, SortKeyHelper.Normalize(name));
            return;
        }

        (ArtistName, PrimaryArtistName, PrimaryArtistSortName) = Artist.GetCreditNames(AlbumArtists.OrderBy(aa => aa.Order).Select(aa => aa.Artist?.Name));
    }

    public override string ToString()
    {
        return $"{Title} — {PrimaryArtistName}";
    }
}
