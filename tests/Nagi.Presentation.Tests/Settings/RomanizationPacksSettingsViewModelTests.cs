using AwesomeAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Nagi.Core.Lyrics.Romanization;
using Nagi.Presentation.Settings;
using NSubstitute;
using Xunit;

namespace Nagi.Presentation.Tests.Settings;

public class RomanizationPacksSettingsViewModelTests
{
    [Fact]
    public async Task RefreshDuringALoad_ShowsOnlyTheRefreshedPacksAndStopsLoading()
    {
        var manager = Substitute.For<IRomanizationPackManager>();
        var load = new TaskCompletionSource<IReadOnlyList<RomanizationPackView>>(TaskCreationOptions.RunContinuationsAsynchronously);
        manager.GetAvailablePacksAsync(false, Arg.Any<CancellationToken>()).Returns(load.Task);
        manager.GetAvailablePacksAsync(true, Arg.Any<CancellationToken>()).Returns([Pack("refreshed")]);
        using var viewModel = new RomanizationPacksSettingsViewModel(manager, NullLogger<RomanizationPacksSettingsViewModel>.Instance);

        var loading = viewModel.LoadRomanizationPacksAsync();
        await viewModel.RefreshRomanizationPacksCommand.ExecuteAsync(null);
        load.SetResult([Pack("stale")]);
        await loading;

        viewModel.RomanizationPacks.Select(pack => pack.Id).Should().Equal("refreshed");
        viewModel.IsLoadingRomanizationPacks.Should().BeFalse();
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task PackCommand_RefreshesOnlyAfterSuccessAndClearsBusy(bool install, bool succeeds)
    {
        var manager = Substitute.For<IRomanizationPackManager>();
        var pending = new TaskCompletionSource<RomanizationPackOperationResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        manager.InstallPackAsync("pack").Returns(pending.Task);
        manager.RemovePackAsync("pack").Returns(pending.Task);
        manager.GetAvailablePacksAsync(false, Arg.Any<CancellationToken>()).Returns([Pack("updated")]);
        using var viewModel = new RomanizationPacksSettingsViewModel(manager, NullLogger<RomanizationPacksSettingsViewModel>.Instance);
        var pack = new RomanizationPackViewModel(Pack("pack"));
        var command = install ? viewModel.InstallRomanizationPackCommand : viewModel.RemoveRomanizationPackCommand;

        var updating = command.ExecuteAsync(pack);
        pack.IsBusy.Should().BeTrue();
        pending.SetResult(succeeds ? RomanizationPackOperationResult.Success() : RomanizationPackOperationResult.Failure("failed"));
        await updating;

        pack.IsBusy.Should().BeFalse();
        await manager.Received(install ? 1 : 0).InstallPackAsync("pack");
        await manager.Received(install ? 0 : 1).RemovePackAsync("pack");
        await manager.Received(succeeds ? 1 : 0).GetAvailablePacksAsync(false, Arg.Any<CancellationToken>());
    }

    private static RomanizationPackView Pack(string id) =>
        new() { CatalogEntry = new RomanizationPackCatalogEntry { Id = id } };
}
