using Nagi.Core.Settings;

namespace Nagi.Core.Lyrics;

public static class LyricsSettings
{
    public static readonly Setting<bool> LyricsRomanization = Setting.Value("LyricsRomanizationEnabled", false);
}
