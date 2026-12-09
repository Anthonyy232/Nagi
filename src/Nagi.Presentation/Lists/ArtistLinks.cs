using Nagi.Core.Model;

namespace Nagi.Presentation.Lists;

public static class ArtistLinks
{
    public static List<string> GetNames(Song? song, ICollection<AlbumArtist>? albumArtists, string? artistName)
    {
        var names = (song?.SongArtists.Count > 0
                ? song.GetCreditedArtists().Select(artist => artist.Name)
                : albumArtists?.OrderBy(a => a.Order).Select(a => a.Artist?.Name) ?? [])
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Select(name => name!)
            .ToList();

        if (names.Count == 0 && !string.IsNullOrWhiteSpace(artistName)) names.Add(artistName);
        return names;
    }

    public static bool ShowsStoredSongName(Song? song, ICollection<AlbumArtist>? albumArtists) =>
        song is not null && !song.SongArtists.Any(link => !string.IsNullOrWhiteSpace(link.Artist?.Name)) &&
        (albumArtists is null || albumArtists.Count == 0);
}
