using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Nagi.Core.Model;

public class SmartPlaylistRule
{
    [Key]
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid SmartPlaylistId { get; set; }

    [ForeignKey("SmartPlaylistId")]
    public virtual SmartPlaylist SmartPlaylist { get; set; } = null!;

    public SmartPlaylistField Field { get; set; }

    public SmartPlaylistOperator Operator { get; set; }

    [StringLength(200)]
    public string? TagName { get; set; }

    [StringLength(1000)]
    public string? Value { get; set; }

    [StringLength(1000)]
    public string? SecondValue { get; set; }

    public int Order { get; set; }
}
