using System.ComponentModel.DataAnnotations;

namespace Nagi.Core.Model;

// Their own table, so scans of Songs don't read them.
public class EmbeddedLyrics
{
    [Key] public Guid SongId { get; set; }

    [Required][MaxLength(50000)] public string Text { get; set; } = string.Empty;
}
