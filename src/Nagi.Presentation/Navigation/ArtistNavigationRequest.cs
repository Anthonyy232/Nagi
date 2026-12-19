using Nagi.Core.Model;

namespace Nagi.Presentation.Navigation;

public record ArtistNavigationRequest
{
    public Guid? ArtistId { get; init; }
    public Song? Song { get; init; }
    public string? ArtistName { get; init; }
}
