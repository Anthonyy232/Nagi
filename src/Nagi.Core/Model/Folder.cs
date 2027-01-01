using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Nagi.Core.Model;

public class Folder
{
    [Key]
    public Guid Id { get; set; } = Guid.NewGuid();

    [StringLength(500)]
    public string Name { get; set; } = string.Empty;

    [Required]
    [StringLength(1000)]
    public string Path { get; set; } = string.Empty;
    internal string PathKey { get; private set; } = null!;

    public DateTime? LastModifiedDate { get; set; }

    public Guid? ParentFolderId { get; set; }

    [ForeignKey("ParentFolderId")]
    public virtual Folder? ParentFolder { get; set; }

    public virtual ICollection<Folder> SubFolders { get; set; } = new List<Folder>();

    public virtual ICollection<Song> Songs { get; set; } = new List<Song>();

    public virtual MusicServer? MusicServer { get; set; }

    public override string ToString()
    {
        return string.IsNullOrEmpty(Name) ? Path : Name;
    }
}
