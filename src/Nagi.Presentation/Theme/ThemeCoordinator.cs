using Microsoft.Extensions.Logging;
using Nagi.Core.Platform;
using Nagi.Core.Playback;
using Nagi.Core.Settings;

namespace Nagi.Presentation.Theme;

/// <summary>
///     Re-themes the app whenever the theme, accent, dynamic theming or player design settings, the playing track or
///     the light or dark theme shown change.
/// </summary>
public sealed class ThemeCoordinator
{
    private static readonly Setting[] ReappliedOn =
    [
        ThemeSettings.Theme, ThemeSettings.AccentColor, ThemeSettings.DynamicTheming, ThemeSettings.PlayerTintIntensity,
        ThemeSettings.PlayerBackgroundMaterial
    ];

    private readonly IThemeService _themeService;
    private readonly SettingsService _settingsService;
    private readonly IMusicPlaybackService _playbackService;
    private readonly IDispatcherService _dispatcherService;
    private readonly ILogger<ThemeCoordinator> _logger;

    public ThemeCoordinator(IThemeService themeService, SettingsService settingsService,
        IMusicPlaybackService playbackService, IDispatcherService dispatcherService, ILogger<ThemeCoordinator> logger)
    {
        _themeService = themeService;
        _settingsService = settingsService;
        _playbackService = playbackService;
        _dispatcherService = dispatcherService;
        _logger = logger;
    }

    /// <summary>
    ///     Applies the saved theme and keeps it applied from now on.
    /// </summary>
    public void Start()
    {
        _settingsService.SettingChanged += OnSettingChanged;
        _playbackService.TrackChanged += Reapply;
        _themeService.ActualThemeChanged += Reapply;
        Reapply();
    }

    private void OnSettingChanged(Setting setting)
    {
        if (ReappliedOn.Contains(setting)) Reapply();
    }

    private void Reapply() => _dispatcherService.TryEnqueue(() =>
    {
        var theme = _settingsService.Get(ThemeSettings.Theme);
        _logger.LogDebug("Applying theme {Theme}", theme);
        _themeService.SetTheme(theme);

        var track = _playbackService.CurrentTrack;
        _themeService.SetColors(ThemePalette.ForTrack(_settingsService.Get(ThemeSettings.DynamicTheming),
            track?.LightSwatchId, track?.DarkSwatchId, _settingsService.Get(ThemeSettings.AccentColor),
            _themeService.IsLightTheme, _settingsService.Get(ThemeSettings.PlayerTintIntensity)));
    });
}
