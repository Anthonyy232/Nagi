using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Nagi.Core.Model;

public class Playlist
{
    [Key]
    public Guid Id { get; set; } = Guid.NewGuid();

    [Required]
    [StringLength(500)]
    public string Name { get; set; } = string.Empty;

    public DateTime DateCreated { get; set; } = DateTime.UtcNow;

    public DateTime DateModified { get; set; } = DateTime.UtcNow;

    [StringLength(5000)]
    public string? Description { get; set; }

    [StringLength(2000)]
    public string? CoverImageUri { get; set; }

    [NotMapped]
    public string? CoverUri => ArtworkUri.Versioned(CoverImageUri, DateModified);

    public virtual ICollection<PlaylistSong> PlaylistSongs { get; set; } = new List<PlaylistSong>();

    public Guid? ServerFolderId { get; set; }

    [ForeignKey(nameof(ServerFolderId))] public virtual Folder? ServerFolder { get; set; }

    [StringLength(200)] public string? RemoteId { get; set; }

    [NotMapped] public bool IsFromServer => ServerFolderId is not null;

    public override string ToString()
    {
        return Name;
    }
}
