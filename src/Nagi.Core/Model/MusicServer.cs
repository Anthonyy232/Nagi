using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Nagi.Core.Model;

public enum MusicServerKind
{
    OpenSubsonic,
    Jellyfin
}

public class MusicServer
{
    [Key] public Guid FolderId { get; set; }

    [ForeignKey(nameof(FolderId))] public virtual Folder Folder { get; set; } = null!;

    public MusicServerKind Kind { get; set; }

    [Required][StringLength(1000)] public string BaseUrl { get; set; } = string.Empty;

    [Required][StringLength(200)] public string UserName { get; set; } = string.Empty;

    [StringLength(100)] public string? UserId { get; set; }

    public bool UsesApiKey { get; set; }
}
