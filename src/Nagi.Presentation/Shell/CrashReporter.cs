using Microsoft.Extensions.Logging;
using Nagi.Core.Backup;
using Nagi.Presentation.Common;
using Nagi.Presentation.Logging;

namespace Nagi.Presentation.Shell;

public sealed class CrashReporter
{
    private readonly IUIService _uiService;
    private readonly IWindowService _windowService;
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

    public async Task<bool> ReportAsync(Exception exception)
    {
        if (_isReporting) return false;
        _isReporting = true;

        _windowService.ShowAndActivate();
        if (!await _uiService.ShowCrashReportDialogAsync(AppLogging.BuildCrashReport(exception))) return true;
        _logger.LogInformation("User requested a full application data reset from the crash dialog.");
        await _appDataReset().ResetAsync();
        _applicationLifecycle.Restart();
        return false;
    }
}
