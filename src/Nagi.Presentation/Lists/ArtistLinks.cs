using Nagi.Core.Model;
using Nagi.Presentation.Navigation;

namespace Nagi.Presentation.Lists;

public sealed record ArtistLink(string Name, ArtistNavigationRequest Target);

public static class ArtistLinks
{
    public static IReadOnlyList<ArtistLink> GetLinks(Song? song, ICollection<AlbumArtist>? albumArtists, string? artistName)
    {
        if (song?.SongArtists.Count == 1 && song.SongArtists.First().Artist is { } only && !string.IsNullOrWhiteSpace(only.Name))
            return [Link(only)];

        var links = new List<ArtistLink>();
        if (song?.SongArtists.Count > 0)
        {
            foreach (var credit in song.SongArtists.OrderBy(credit => credit.Order))
                if (!string.IsNullOrWhiteSpace(credit.Artist?.Name)) links.Add(Link(credit.Artist));
        }
        else if (albumArtists is not null)
        {
            foreach (var credit in albumArtists.OrderBy(credit => credit.Order))
                if (!string.IsNullOrWhiteSpace(credit.Artist?.Name)) links.Add(Link(credit.Artist));
        }

        if (links.Count == 0 && !string.IsNullOrWhiteSpace(artistName))
        {
            var resolveFromSong = song is not null && albumArtists is not { Count: > 0 };
            links.Add(new ArtistLink(artistName, new ArtistNavigationRequest
            {
                Song = song,
                ArtistName = resolveFromSong ? null : artistName
            }));
        }
        return links;
    }

    private static ArtistLink Link(Artist artist) =>
        new(artist.Name, new ArtistNavigationRequest { ArtistId = artist.Id, ArtistName = artist.Name });
}
