using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Nagi.Core.Model;

public class AlbumArtist : IArtistCredit
{
    public Guid AlbumId { get; set; }

    [ForeignKey("AlbumId")]
    public virtual Album Album { get; set; } = null!;

    public Guid ArtistId { get; set; }

    [ForeignKey("ArtistId")]
    public virtual Artist Artist { get; set; } = null!;

    public int Order { get; set; }

    [StringLength(500)]
    public string? SortName { get; set; }
}
