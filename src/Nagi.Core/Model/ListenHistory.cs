using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Nagi.Core.Model;

public class ListenHistory
{
    [Key]
    public long Id { get; set; }

    [Required]
    public Guid SongId { get; set; }

    [ForeignKey("SongId")]
    public virtual Song Song { get; set; } = null!;

    public DateTime ListenTimestampUtc { get; set; } = DateTime.UtcNow;

    public bool IsEligibleForScrobbling { get; set; }

    public long ListenDurationTicks { get; set; }

    public PlaybackEndReason EndReason { get; set; }

    public PlaybackContextType ContextType { get; set; }

    public Guid? ContextId { get; set; }

    public bool IsSubmittedToLastFm { get; set; }

    public bool IsSubmittedToListenBrainz { get; set; }

    public bool IsSubmittedToServer { get; set; }
}

public enum PlaybackEndReason
{
    Finished = 0,

    Skipped = 1,

    PausedAndAbandoned = 2
}

public enum PlaybackContextType
{
    Album = 0,

    Artist = 1,

    Playlist = 2,

    SmartPlaylist = 3,

    Folder = 4,

    Genre = 5,

    Search = 6,

    Library = 7,

    Transient = 8
}
