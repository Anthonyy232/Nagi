using AwesomeAssertions;
using Nagi.Core.Platform;
using Nagi.Core.Settings;
using Nagi.Presentation.Common;
using Nagi.Presentation.Navigation;
using Nagi.Presentation.Shell;
using NSubstitute;
using Xunit;

namespace Nagi.Presentation.Tests.Shell;

public class SupportPromptViewModelTests
{
    private readonly SettingsService _settings = TestSettings.Create();
    private readonly IExternalLauncher _launcher = Substitute.For<IExternalLauncher>();
    private readonly IAppPackage _package = Substitute.For<IAppPackage>();

    private SupportPromptViewModel Launch() => new(_settings, _launcher, _package);

    private SupportPromptViewModel LaunchUntilAsked()
    {
        for (var launch = 1; launch < 5; launch++)
            Launch().IsOpen.Should().BeFalse();
        return Launch();
    }

    [Fact]
    public void Asks_FromTheFifthLaunch_UntilAnswered()
    {
        LaunchUntilAsked().IsOpen.Should().BeTrue();
        var prompt = Launch();
        prompt.IsOpen.Should().BeTrue();

        prompt.DismissCommand.Execute(null);

        prompt.IsOpen.Should().BeFalse();
        Launch().IsOpen.Should().BeFalse();
    }

    [Theory]
    [InlineData(false, AppLinks.Repository)]
    [InlineData(true, "https://store.example/review")]
    public async Task OpenPage_OpensWhereNagiCameFrom_AndNeverAsksAgain(bool isStoreInstall, string page)
    {
        if (isStoreInstall) _package.StoreReview.Returns(new SupportLink(new Uri(page), "Enjoying Nagi?", "Rate it"));

        var prompt = LaunchUntilAsked();
        if (isStoreInstall) prompt.ActionText.Should().Be("Rate it");
        await prompt.OpenPageCommand.ExecuteAsync(null);

        await _launcher.Received(1).OpenUriAsync(new Uri(page));
        Launch().IsOpen.Should().BeFalse();
    }
}
