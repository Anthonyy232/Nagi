using Microsoft.Extensions.Logging;
using Nagi.Core.Platform;
using Nagi.Core.Settings;

namespace Nagi.Presentation.Shell;

public sealed class WindowBehavior
{
    private readonly IWindowService _windowService;
    private readonly IApplicationLifecycle _applicationLifecycle;
    private readonly SettingsService _settingsService;
    private readonly IDispatcherService _dispatcherService;
    private readonly ILogger<WindowBehavior> _logger;

    public WindowBehavior(IWindowService windowService, IApplicationLifecycle applicationLifecycle,
        SettingsService settingsService, IDispatcherService dispatcherService, ILogger<WindowBehavior> logger)
    {
        _windowService = windowService;
        _applicationLifecycle = applicationLifecycle;
        _settingsService = settingsService;
        _dispatcherService = dispatcherService;
        _logger = logger;

        _windowService.Closing += OnClosing;
        _windowService.Minimized += OnMinimized;
    }

    private bool StartMinimized => _settingsService.Get(ShellSettings.StartMinimized);
    private bool HideToTray => _settingsService.Get(ShellSettings.HideToTray);
    private bool MinimizeToMiniPlayer => _settingsService.Get(ShellSettings.MinimizeToMiniPlayer);

    public void ShowWhileLoading()
    {
        if (!StartMinimized) _windowService.ShowAndActivate();
    }

    public void ShowWhenLoaded(bool activatedExternally)
    {
        if (activatedExternally || !StartMinimized) _windowService.ShowAndActivate();
        else if (MinimizeToMiniPlayer) _windowService.ShowMiniPlayer();
        else if (HideToTray) _windowService.Hide();
        else _windowService.ShowMinimized();
    }

    private void OnMinimized()
    {
        if (MinimizeToMiniPlayer && !_applicationLifecycle.IsShowingOnboarding) _windowService.ShowMiniPlayer();
    }

    private void OnClosing(WindowClosingEventArgs args)
    {
        if (_windowService.IsExiting || !HideToTray || _applicationLifecycle.IsShowingOnboarding) return;

        args.Cancel = true;
        _logger.LogDebug("'Hide to Tray' is enabled. Intercepting close and hiding window");
        _dispatcherService.TryEnqueue(_windowService.Hide);
    }
}
