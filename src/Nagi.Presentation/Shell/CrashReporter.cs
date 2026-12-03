using Microsoft.Extensions.Logging;
using Nagi.Core.Backup;
using Nagi.Presentation.Common;
using Nagi.Presentation.Logging;

namespace Nagi.Presentation.Shell;

public sealed class CrashReporter
{
    private readonly IUIService _uiService;
    private readonly IWindowService _windowService;
    // Lazy: the crash may come from its graph.
    private readonly Func<IAppDataReset> _appDataReset;
    private readonly IApplicationLifecycle _applicationLifecycle;
    private readonly ILogger<CrashReporter> _logger;
    private bool _isReporting;

    public CrashReporter(IUIService uiService, IWindowService windowService, Func<IAppDataReset> appDataReset,
        IApplicationLifecycle applicationLifecycle, ILogger<CrashReporter> logger)
    {
        _uiService = uiService;
        _windowService = windowService;
        _appDataReset = appDataReset;
        _applicationLifecycle = applicationLifecycle;
        _logger = logger;
    }

    /// <summary>Call on the UI thread.</summary>
    /// <returns>Whether the caller must exit; false while restarting or while an earlier crash is being reported.</returns>
    public async Task<bool> ReportAsync(Exception exception)
    {
        if (_isReporting) return false;
        _isReporting = true;

        // Startup can fail before the window shows.
        _windowService.ShowAndActivate();
        if (!await _uiService.ShowCrashReportDialogAsync(AppLogging.BuildCrashReport(exception))) return true;
        _logger.LogInformation("User requested a full application data reset from the crash dialog.");
        await _appDataReset().ResetAsync();
        _applicationLifecycle.Restart();
        return false;
    }
}
