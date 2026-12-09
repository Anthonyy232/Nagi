using System.ComponentModel.DataAnnotations;

namespace Nagi.Core.Model;

public class Genre
{
    private static readonly string UnknownName = string.Format(Resources.Strings.Format_Unknown, Resources.Strings.Label_Genre);

    [Key]
    public Guid Id { get; set; } = Guid.NewGuid();

    [Required]
    [StringLength(100)]
    public string Name { get; set; } = UnknownName;

    public virtual ICollection<Song> Songs { get; set; } = new List<Song>();

    public override string ToString()
    {
        return Name;
    }
}
