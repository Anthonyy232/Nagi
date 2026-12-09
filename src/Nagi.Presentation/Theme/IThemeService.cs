namespace Nagi.Presentation.Theme;

public interface IThemeService
{
    bool IsLightTheme { get; }

    event Action? ActualThemeChanged;

    void SetTheme(AppTheme theme);

    void SetColors(ThemePalette palette);
}
