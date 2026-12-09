using MaterialColorUtilities.ColorAppearance;
using MaterialColorUtilities.Utils;

namespace Nagi.Presentation.Theme;

public readonly record struct ThemePalette(
    ArgbColor Primary,
    ArgbColor MediaOnImageAccent,
    ArgbColor PlayerTint,
    ArgbColor PlayerBackground,
    ArgbColor FullScreenBackground,
    ArgbColor AccentText)
{
    private const double MinimumMediaOnImageLuminance = 0.31;
    private static readonly ArgbColor White = ArgbColor.FromRgb(byte.MaxValue, byte.MaxValue, byte.MaxValue);

    public static ArgbColor BrandAccentColor { get; } = ArgbColor.FromRgb(0x26, 0x85, 0x4D);

    public static ThemePalette ForTrack(bool dynamicTheming, string? lightSwatchId, string? darkSwatchId,
        ArgbColor? accent, bool isLightTheme, double tintIntensity)
    {
        if (!dynamicTheming || !ArgbColor.TryParseHex(isLightTheme ? lightSwatchId : darkSwatchId, out var swatch))
            return ForAccent(accent, isLightTheme, tintIntensity);

        return Create(swatch, isLightTheme, tintIntensity,
            ArgbColor.TryParseHex(darkSwatchId, out var darkSwatch) ? darkSwatch : swatch);
    }

    public static ThemePalette ForAccent(ArgbColor? accent, bool isLightTheme, double tintIntensity) =>
        Create(accent ?? BrandAccentColor, isLightTheme, tintIntensity);

    public static ThemePalette Create(ArgbColor primary, bool isLightTheme, double tintIntensity,
        ArgbColor? mediaOnImageSource = null)
    {
        var baseChannel = isLightTheme ? byte.MaxValue : byte.MinValue;
        var playerTint = ArgbColor.FromRgb(
            BlendChannel(baseChannel, primary.R, tintIntensity),
            BlendChannel(baseChannel, primary.G, tintIntensity),
            BlendChannel(baseChannel, primary.B, tintIntensity));

        return new ThemePalette(
            primary,
            GetMediaOnImageAccent(mediaOnImageSource ?? primary),
            playerTint,
            ClampTone(playerTint, isLightTheme ? 85 : 0, isLightTheme ? 100 : 35),
            ClampTone(playerTint, isLightTheme ? 85 : 0, isLightTheme ? 100 : 15),
            ClampTone(primary, isLightTheme ? 0 : 80, isLightTheme ? 40 : 100));
    }

    private static ArgbColor ClampTone(ArgbColor color, double minimum, double maximum)
    {
        var hct = Hct.FromInt(ColorUtils.ArgbFromRgb(color.R, color.G, color.B));
        var tone = Math.Clamp(hct.Tone, minimum, maximum);
        if (tone == hct.Tone) return color;

        hct.Tone = tone;
        var argb = hct.ToInt();
        return ArgbColor.FromRgb((byte)(argb >> 16), (byte)(argb >> 8), (byte)argb);
    }

    private static ArgbColor GetMediaOnImageAccent(ArgbColor color)
    {
        var opaqueColor = ArgbColor.FromRgb(color.R, color.G, color.B);
        if (GetRelativeLuminance(opaqueColor) >= MinimumMediaOnImageLuminance) return opaqueColor;

        var low = 0.0;
        var high = 1.0;
        for (var i = 0; i < 8; i++)
        {
            var amount = (low + high) / 2;
            if (GetRelativeLuminance(BlendColors(opaqueColor, White, amount)) >= MinimumMediaOnImageLuminance)
                high = amount;
            else
                low = amount;
        }

        return BlendColors(opaqueColor, White, high);
    }

    private static ArgbColor BlendColors(ArgbColor from, ArgbColor to, double amount) =>
        ArgbColor.FromRgb(
            BlendChannel(from.R, to.R, amount),
            BlendChannel(from.G, to.G, amount),
            BlendChannel(from.B, to.B, amount));

    private static byte BlendChannel(byte from, byte to, double amount) => (byte)(from + ((to - from) * amount));

    internal static double GetRelativeLuminance(ArgbColor color) =>
        ColorUtils.XyzFromArgb(ColorUtils.ArgbFromRgb(color.R, color.G, color.B))[1] / 100;
}
