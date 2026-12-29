using System.Globalization;
using System.Text.RegularExpressions;
using Nagi.Core.Model;
using Nagi.Core.Settings;

namespace Nagi.Core.Presence;

public static partial class PresenceSettings
{
    public const string TitleField = "{title}";
    public const string ArtistField = "{artist}";
    public const string AlbumField = "{album}";

    private static readonly Dictionary<string, Func<Song, string?>> Fields = new()
    {
        [TitleField] = song => song.Title,
        [ArtistField] = song => song.ArtistName,
        [AlbumField] = song => song.Album?.Title,
        ["{year}"] = song => Number(song.Year),
        ["{genre}"] = song => string.Join(", ", song.Genres.Select(g => g.Name).Order()),
        ["{track}"] = song => Number(song.TrackNumber),
        ["{disc}"] = song => Number(song.DiscNumber),
        ["{albumArtist}"] = song => song.Album?.ArtistName
    };

    public static IEnumerable<string> FormatFields => Fields.Keys;

    private static string? Number(int? value) => value is > 0 ? value.Value.ToString(CultureInfo.InvariantCulture) : null;

    [GeneratedRegex(@"\{[a-zA-Z]+\}")]
    private static partial Regex FieldPattern();

    internal static string? Fill(string format, Song song)
    {
        if (string.IsNullOrWhiteSpace(format)) return null;
        var text = FieldPattern().Replace(format, match =>
            Fields.TryGetValue(match.Value, out var read) ? read(song) ?? string.Empty : match.Value).Trim();
        // Discord rejects text under 2 characters.
        return text.Length < 2 ? null : text;
    }

    public static readonly Setting<bool> DiscordRichPresence = Setting.Value("DiscordRichPresenceEnabled", false);
    public static readonly Setting<bool> DiscordHideWhenPaused = Setting.Value("DiscordHideWhenPausedEnabled", false);

    public static readonly Setting<string> DiscordDetailsFormat = Setting.Value("DiscordDetailsFormat", string.Empty);

    public static readonly Setting<string> DiscordStateFormat = Setting.Value("DiscordStateFormat", string.Empty);
}
