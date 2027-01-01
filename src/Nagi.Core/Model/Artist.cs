using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Nagi.Core.Model;

public class Artist
{
    public static string UnknownArtistName { get; } = string.Format(Resources.Strings.Format_Unknown, Resources.Strings.Label_Artist);
    public static string ArtistSeparator => Resources.Strings.ArtistSeparator;

    [Key]
    public Guid Id { get; set; } = Guid.CreateVersion7();

    [Required]
    [StringLength(500)]
    public string Name { get; set; } = UnknownArtistName;

    [Required]
    [StringLength(500)]
    public string SortName { get; set; } = string.Empty;

    [StringLength(50000)]
    public string? Biography { get; set; }

    [StringLength(100)]
    public string? BiographySource { get; set; }

    [StringLength(1000)]
    public string? LocalImageCachePath { get; set; }

    public DateTime? ImageModifiedUtc { get; set; }

    [NotMapped]
    public string? ImageUri => ArtworkUri.Versioned(LocalImageCachePath, ImageModifiedUtc);

    public void SetImage(string? path)
    {
        LocalImageCachePath = path;
        ImageModifiedUtc = DateTime.UtcNow;
    }

    public DateTime? MetadataLastCheckedUtc { get; set; }

    [StringLength(100)]
    public string? MusicBrainzId { get; set; }

    public virtual ICollection<SongArtist> SongArtists { get => field ??= []; set; }

    public virtual ICollection<AlbumArtist> AlbumArtists { get => field ??= []; set; }

    public const int MaxCreditLength = 2000;

    public static string GetDisplayName(IEnumerable<string?>? artistNames)
    {
        var displayName = string.Join(ArtistSeparator, artistNames?.Where(n => !string.IsNullOrWhiteSpace(n)) ?? []);
        return displayName.Length == 0 ? UnknownArtistName : displayName;
    }

    internal static (string Display, string Primary, string PrimarySortKey) GetCreditNames<TCredit>(
        ICollection<TCredit> credits) where TCredit : IArtistCredit
    {
        if (credits.Count == 1 && credits.First().Artist?.Name is { Length: > 0 } name)
            return (name, name, SortKeyHelper.Normalize(name));

        var names = credits.OrderBy(credit => credit.Order).Select(credit => credit.Artist?.Name)
            .Where(n => !string.IsNullOrEmpty(n)).Cast<string>().ToList();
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

internal interface IArtistCredit
{
    Guid ArtistId { get; }
    Artist Artist { get; set; }
    int Order { get; set; }
    string? SortName { get; set; }
}
