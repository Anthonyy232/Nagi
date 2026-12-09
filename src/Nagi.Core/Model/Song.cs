using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Nagi.Core.Model;

public class Song
{
    [Key] public Guid Id { get; set; } = Guid.NewGuid();

    public static string UnknownTitle { get; } = string.Format(Resources.Strings.Format_Unknown, Resources.Strings.Label_Title);

    [Required][StringLength(500)] public string Title { get; set; } = UnknownTitle;

    [Required]
    [StringLength(500)]
    public string SortTitle { get; set; } = string.Empty;

    [StringLength(500)]
    public string? TaggedSortTitle { get; set; }

    public Guid? AlbumId { get; set; }

    [ForeignKey("AlbumId")] public virtual Album? Album { get; set; }

    [StringLength(200)] public string? Composer { get; set; }

    [Required] public Guid FolderId { get; set; }

    [ForeignKey("FolderId")] public virtual Folder Folder { get; set; } = null!;

    public long DurationTicks { get; set; }

    [NotMapped]
    public TimeSpan Duration
    {
        get => TimeSpan.FromTicks(DurationTicks);
        set => DurationTicks = value.Ticks;
    }

    [StringLength(2000)] public string? AlbumArtUriFromTrack { get; set; }

    [Required][StringLength(1000)] public string FilePath { get; set; } = string.Empty;

    [StringLength(200)] public string? RemoteId { get; set; }

    [NotMapped] public bool IsFromServer => RemoteId is not null;

    [NotMapped] public string FileExtension => Path.GetExtension(FilePath).ToLowerInvariant();

    [StringLength(64)] public string? RemoteHash { get; set; }

    [StringLength(200)] public string? RemoteCoverArtId { get; set; }

    public bool IsLovedSyncPending { get; set; }

    [Required]
    [StringLength(1000)]
    public string DirectoryPath { get; set; } = string.Empty;

    public int? Year { get; set; }
    public int? TrackNumber { get; set; }
    public int? TrackCount { get; set; }
    public int? DiscNumber { get; set; }
    public int? DiscCount { get; set; }
    public int? SampleRate { get; set; }
    public int? Bitrate { get; set; }
    public int? Channels { get; set; }
    public DateTime? DateAddedToLibrary { get; set; } = DateTime.UtcNow;
    public DateTime? FileCreatedDate { get; set; }
    public DateTime? FileModifiedDate { get; set; }
    [StringLength(50)] public string? LightSwatchId { get; set; }
    [StringLength(50)] public string? DarkSwatchId { get; set; }

    public int? Rating { get; set; }

    public bool IsLoved { get; set; }

    public int PlayCount { get; set; }

    public int SkipCount { get; set; }

    public DateTime? LastPlayedDate { get; set; }

    public long TotalListenTimeTicks { get; set; }

    [StringLength(1000)]
    public string? LrcFilePath { get; set; }

    public DateTime? LyricsLastCheckedUtc { get; set; }

    public double? Bpm { get; set; }

    public double? ReplayGainTrackGain { get; set; }

    public double? ReplayGainTrackPeak { get; set; }

    [StringLength(200)]
    public string? Grouping { get; set; }

    [StringLength(1000)]
    public string? Copyright { get; set; }

    [StringLength(1000)]
    public string? Comment { get; set; }

    [StringLength(200)]
    public string? Conductor { get; set; }

    [StringLength(100)]
    public string? MusicBrainzTrackId { get; set; }

    [StringLength(100)]
    public string? MusicBrainzReleaseId { get; set; }

    [StringLength(100)]
    public string? MusicBrainzReleaseGroupId { get; set; }

    public string? Tags { get; set; }

    public virtual EmbeddedLyrics? EmbeddedLyrics { get; set; }
    public virtual ICollection<SongArtist> SongArtists { get; set; } = new List<SongArtist>();
    public virtual ICollection<Genre> Genres { get; set; } = new List<Genre>();
    public virtual ICollection<PlaylistSong> PlaylistSongs { get; set; } = new List<PlaylistSong>();
    public virtual ICollection<ListenHistory> ListenHistory { get; set; } = new List<ListenHistory>();

    [StringLength(Artist.MaxCreditLength)]
    public string ArtistName { get; set; } = Artist.UnknownArtistName;

    [StringLength(500)]
    public string PrimaryArtistName { get; set; } = Artist.UnknownArtistName;

    [Required]
    [StringLength(500)]
    public string PrimaryArtistSortName { get; set; } = string.Empty;

    public List<Artist> GetCreditedArtists() =>
        SongArtists.OrderBy(sa => sa.Order).Select(sa => sa.Artist).OfType<Artist>().ToList();

    public void SyncDenormalizedFields()
    {
        SortTitle = TaggedSortTitle ?? SortKeyHelper.Normalize(Title);

        if (SongArtists.Count == 1 && SongArtists.First().Artist?.Name is { Length: > 0 } name)
        {
            (ArtistName, PrimaryArtistName, PrimaryArtistSortName) = (name, name, SortKeyHelper.Normalize(name));
            return;
        }

        (ArtistName, PrimaryArtistName, PrimaryArtistSortName) = Artist.GetCreditNames(GetCreditedArtists().Select(artist => artist.Name));
    }

    public override string ToString()
    {
        return $"{Title} — {ArtistName}";
    }

    public override bool Equals(object? obj)
    {
        if (obj is not Song other) return false;
        return Id.Equals(other.Id);
    }

    public override int GetHashCode()
    {
        return Id.GetHashCode();
    }
}
