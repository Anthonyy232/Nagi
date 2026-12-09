using Nagi.Core.Settings;

namespace Nagi.Core.Presence;

public static class PresenceSettings
{
    public const string TitleField = "{title}";
    public const string ArtistField = "{artist}";
    public const string AlbumField = "{album}";

    public static readonly Setting<bool> DiscordRichPresence = Setting.Value("DiscordRichPresenceEnabled", false);
    public static readonly Setting<bool> DiscordHideWhenPaused = Setting.Value("DiscordHideWhenPausedEnabled", false);

    public static readonly Setting<string> DiscordDetailsFormat = Setting.Value("DiscordDetailsFormat", string.Empty);

    public static readonly Setting<string> DiscordStateFormat = Setting.Value("DiscordStateFormat", string.Empty);
}
