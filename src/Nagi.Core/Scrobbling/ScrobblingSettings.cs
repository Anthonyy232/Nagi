using Nagi.Core.Settings;

namespace Nagi.Core.Scrobbling;

public static class ScrobblingSettings
{
    public static readonly Setting<bool> ListenBrainzScrobbling = Setting.Value("ListenBrainzScrobblingEnabled", false);
    public static readonly Setting<bool> ListenBrainzNowPlaying = Setting.Value("ListenBrainzNowPlayingEnabled", false);

    public static readonly Setting<string?> ListenBrainzServerUrl = Setting.Value<string?>("ListenBrainzServerUrl", null);

    public static readonly Setting<DateTime?> ListenBrainzEnabledSinceUtc = new("ListenBrainzEnabledSinceUtcTicks",
        () => null,
        stored => stored is long ticks && ticks > 0 && ticks <= DateTime.MaxValue.Ticks
            ? new DateTime(ticks, DateTimeKind.Utc)
            : null,
        timestamp => timestamp?.ToUniversalTime().Ticks ?? 0L);
}
