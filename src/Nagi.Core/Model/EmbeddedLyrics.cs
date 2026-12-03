using System.ComponentModel.DataAnnotations;

namespace Nagi.Core.Model;

/// <summary>
///     Lyrics a song's file carries, in a table of their own so scans of the songs table don't read them.
/// </summary>
public class EmbeddedLyrics
{
    [Key] public Guid SongId { get; set; }

    [Required][MaxLength(50000)] public string Text { get; set; } = string.Empty;
}
