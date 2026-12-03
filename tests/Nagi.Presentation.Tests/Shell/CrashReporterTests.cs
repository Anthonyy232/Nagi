using AwesomeAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Nagi.Core.Backup;
using Nagi.Presentation.Common;
using Nagi.Presentation.Shell;
using NSubstitute;
using Xunit;

namespace Nagi.Presentation.Tests.Shell;

public class CrashReporterTests
{
    private readonly IUIService _ui = Substitute.For<IUIService>();
    private readonly IWindowService _window = Substitute.For<IWindowService>();
    private readonly IAppDataReset _reset = Substitute.For<IAppDataReset>();
    private readonly IApplicationLifecycle _lifecycle = Substitute.For<IApplicationLifecycle>();
    private readonly CrashReporter _reporter;

    public CrashReporterTests() =>
        _reporter = new CrashReporter(_ui, _window, () => _reset, _lifecycle, NullLogger<CrashReporter>.Instance);

    [Fact]
    public async Task Report_ResetsTheDataAndRestartsInsteadOfExiting_WhenResetIsChosen()
    {
        _ui.ShowCrashReportDialogAsync(Arg.Any<string>()).Returns(true);

        var exit = await _reporter.ReportAsync(new InvalidOperationException());

        exit.Should().BeFalse();
        Received.InOrder(() =>
        {
            _window.ShowAndActivate();
            _ui.ShowCrashReportDialogAsync(Arg.Any<string>());
            _reset.ResetAsync();
            _lifecycle.Restart();
        });
    }

    [Fact]
    public async Task Report_ExitsWithoutTouchingTheData_WhenClosed()
    {
        var exit = await _reporter.ReportAsync(new InvalidOperationException());

        exit.Should().BeTrue();
        await _reset.DidNotReceive().ResetAsync();
        _lifecycle.DidNotReceive().Restart();
    }

    [Fact]
    public async Task Report_LeavesACrashWhileReportingToTheFirstReport()
    {
        var dialog = new TaskCompletionSource<bool>();
        _ui.ShowCrashReportDialogAsync(Arg.Any<string>()).Returns(dialog.Task);
        var first = _reporter.ReportAsync(new InvalidOperationException());

        var second = _reporter.ReportAsync(new InvalidOperationException());
        dialog.SetResult(false);

        (await second).Should().BeFalse();
        (await first).Should().BeTrue();
        await _ui.Received(1).ShowCrashReportDialogAsync(Arg.Any<string>());
    }
}
