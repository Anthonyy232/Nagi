using AwesomeAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Nagi.Presentation.Settings;
using Xunit;

namespace Nagi.Presentation.Tests.Settings;

public class FFmpegSetupViewModelTests
{
    [Fact]
    public async Task Recheck_ShowsCheckingUntilTheCheckCompletes()
    {
        var check = new TaskCompletionSource<bool>();
        var viewModel = new FFmpegSetupViewModel(() => check.Task, NullLogger.Instance);

        var recheck = viewModel.RecheckAsync();
        viewModel.Status.Should().Be(FFmpegSetupStatus.Checking);

        check.SetResult(true);

        (await recheck).Should().BeTrue();
        viewModel.Status.Should().Be(FFmpegSetupStatus.Detected);
    }

    [Fact]
    public async Task Recheck_AfterProbeFailure_AllowsRetry()
    {
        var check = Task.FromException<bool>(new IOException());
        var viewModel = new FFmpegSetupViewModel(() => check, NullLogger.Instance);

        (await viewModel.RecheckAsync()).Should().BeFalse();
        viewModel.IsMissing.Should().BeTrue();

        check = Task.FromResult(true);
        (await viewModel.RecheckAsync()).Should().BeTrue();
        viewModel.IsDetected.Should().BeTrue();
    }
}
