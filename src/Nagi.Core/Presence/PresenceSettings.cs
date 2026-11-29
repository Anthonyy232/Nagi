using Nagi.Core.Settings;

namespace Nagi.Core.Presence;

public static class PresenceSettings
{
    public static readonly Setting<bool> DiscordRichPresence = Setting.Value("DiscordRichPresenceEnabled", false);
    public static readonly Setting<bool> DiscordHideWhenPaused = Setting.Value("DiscordHideWhenPausedEnabled", false);
}
