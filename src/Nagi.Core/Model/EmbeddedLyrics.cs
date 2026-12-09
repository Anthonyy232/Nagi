using System.ComponentModel.DataAnnotations;

namespace Nagi.Core.Model;

public class EmbeddedLyrics
{
    [Key] public Guid SongId { get; set; }

    [Required][StringLength(50000)] public string Text { get; set; } = string.Empty;
}
