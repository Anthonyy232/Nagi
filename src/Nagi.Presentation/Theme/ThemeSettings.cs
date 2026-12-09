using Nagi.Core.Settings;

namespace Nagi.Presentation.Theme;

public static class ThemeSettings
{
    public static readonly Setting<AppTheme> Theme = Setting.EnumName("AppTheme", AppTheme.Default);
    public static readonly Setting<BackdropMaterial> BackdropMaterial = Setting.EnumName("BackdropMaterial", Nagi.Presentation.Theme.BackdropMaterial.Mica);
    public static readonly Setting<bool> DynamicTheming = Setting.Value("DynamicThemingEnabled", true);

    public static readonly Setting<ArgbColor?> AccentColor = new("AccentColor", () => null,
        stored => stored is string hex && ArgbColor.TryParseHex(hex, out var color) ? color : null,
        color => color?.ToHex());

    public static readonly Setting<PlayerBackgroundMaterial> PlayerBackgroundMaterial =
        Setting.EnumName("PlayerBackgroundMaterial", Nagi.Presentation.Theme.PlayerBackgroundMaterial.Acrylic);

    public static readonly Setting<double> PlayerTintIntensity =
        Setting.Value("PlayerTintIntensity", 1.0, intensity => Math.Clamp(intensity, 0.0, 1.0));
}
