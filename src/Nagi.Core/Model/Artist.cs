using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Nagi.Core.Model;

public class Artist
{
    public static string UnknownArtistName { get; } = string.Format(Resources.Strings.Format_Unknown, Resources.Strings.Label_Artist);
    public static string ArtistSeparator => Resources.Strings.ArtistSeparator;

    [Key]
    public Guid Id { get; set; } = Guid.NewGuid();

    [Required]
    [MaxLength(500)]
    public string Name { get; set; } = UnknownArtistName;

    /// <summary>The first of its songs' and albums' sort tags, else the name's key; an import applies the tags.</summary>
    [Required]
    [MaxLength(500)]
    public string SortName { get; set; } = string.Empty;

    [MaxLength(50000)]
    public string? Biography { get; set; }

    /// <summary>Null for a biography found before sources were recorded.</summary>
    [MaxLength(100)]
    public string? BiographySource { get; set; }

    [MaxLength(1000)]
    public string? LocalImageCachePath { get; set; }

    /// <summary>Null if unchanged since this was recorded.</summary>
    public DateTime? ImageModifiedUtc { get; set; }

    [NotMapped]
    public string? ImageUri => ArtworkUri.Versioned(LocalImageCachePath, ImageModifiedUtc);

    // Images are replaced in place, so the time versions ImageUri.
    public void SetImage(string? path)
    {
        LocalImageCachePath = path;
        ImageModifiedUtc = DateTime.UtcNow;
    }

    /// <summary>Null: still to check, or the last lookup failed.</summary>
    public DateTime? MetadataLastCheckedUtc { get; set; }

    [MaxLength(100)]
    public string? MusicBrainzId { get; set; }

    public virtual ICollection<SongArtist> SongArtists { get; set; } = new List<SongArtist>();

    public virtual ICollection<AlbumArtist> AlbumArtists { get; set; } = new List<AlbumArtist>();

    public const int MaxCreditLength = 2000;

    public static string GetDisplayName(IEnumerable<string?>? artistNames)
    {
        var displayName = string.Join(ArtistSeparator, artistNames?.Where(n => !string.IsNullOrWhiteSpace(n)) ?? []);
        return displayName.Length == 0 ? UnknownArtistName : displayName;
    }

    internal static (string Display, string Primary, string PrimarySortKey) GetCreditNames(IEnumerable<string?> namesInOrder)
    {
        var names = namesInOrder.Where(name => !string.IsNullOrEmpty(name)).Cast<string>().ToList();
        if (names.Count == 0) return (UnknownArtistName, UnknownArtistName, SortKeyHelper.Normalize(UnknownArtistName));

        var display = GetDisplayName(names);
        if (display.Length > MaxCreditLength) display = display[..(MaxCreditLength - 3)] + "...";
        return (display, names[0], SortKeyHelper.Normalize(names[0]));
    }

    public override string ToString()

    {
        return Name;
    }
}
