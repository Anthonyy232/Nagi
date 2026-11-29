using Nagi.Core.Settings;

namespace Nagi.Core.Scrobbling;

public static class ScrobblingSettings
{
    public static readonly Setting<bool> LastFmScrobbling = Setting.Value("LastFmScrobblingEnabled", false);
    public static readonly Setting<bool> LastFmNowPlaying = Setting.Value("LastFmNowPlayingEnabled", false);

    /// <summary>
    ///     The token of a Last.fm sign-in waiting for the user to approve it in the browser, or null. Only valid
    ///     during that sign-in, so not backed up.
    /// </summary>
    public static readonly Setting<string?> LastFmAuthToken =
        new("LastFmAuthToken", () => null, stored => stored as string, token => token) { IsBackedUp = false };

    public static readonly Setting<bool> ListenBrainzScrobbling = Setting.Value("ListenBrainzScrobblingEnabled", false);
    public static readonly Setting<bool> ListenBrainzNowPlaying = Setting.Value("ListenBrainzNowPlayingEnabled", false);

    /// <summary>Null for the default server (api.listenbrainz.org).</summary>
    public static readonly Setting<string?> ListenBrainzServerUrl = Setting.Value<string?>("ListenBrainzServerUrl", null);

    /// <summary>
    ///     When the ListenBrainz account was connected, in UTC. The offline queue ignores listens from before it.
    ///     Null while no account is connected.
    /// </summary>
    public static readonly Setting<DateTime?> ListenBrainzEnabledSinceUtc = new("ListenBrainzEnabledSinceUtcTicks",
        () => null,
        stored => stored is long ticks and not 0 ? new DateTime(ticks, DateTimeKind.Utc) : null,
        timestamp => timestamp?.ToUniversalTime().Ticks ?? 0L);
}
