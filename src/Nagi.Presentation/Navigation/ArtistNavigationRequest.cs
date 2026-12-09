using Nagi.Core.Model;

namespace Nagi.Presentation.Navigation;

public record ArtistNavigationRequest
{
    public Song? Song { get; init; }
    public string? ArtistName { get; init; }
}
