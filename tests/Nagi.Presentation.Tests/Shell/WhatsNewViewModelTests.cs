using Nagi.Core.Platform;
using Nagi.Presentation.Common;
using Nagi.Presentation.Shell;
using NSubstitute;
using Xunit;

namespace Nagi.Presentation.Tests.Shell;

public class WhatsNewViewModelTests
{
    private readonly ISettingsStore _settings = Substitute.For<ISettingsStore>();
    private readonly IUIService _ui = Substitute.For<IUIService>();
    private readonly IWindowService _window = Substitute.For<IWindowService>();

    private WhatsNewViewModel Launch(string version)
    {
        var app = Substitute.For<IAppInfoService>();
        app.GetAppVersion().Returns(version);
        var notes = new WhatsNewViewModel(_settings, app, _ui, _window);
        notes.OnShellLoaded();
        return notes;
    }

    [Fact]
    public async Task FreshInstallStaysQuietAndAnUpgradeCanBeReopenedFromSettings()
    {
        _window.IsVisible.Returns(true);
        _ui.ShowWhatsNewAsync(Arg.Any<string>()).Returns(true);

        Launch("3.9.0");
        Launch("3.10.0");
        var settings = Launch("3.10.0");

        await _ui.DidNotReceive().ShowWhatsNewAsync("3.9.0");
        await _ui.Received(1).ShowWhatsNewAsync("3.10.0");
        await settings.ShowCommand.ExecuteAsync(null);
        await _ui.Received(2).ShowWhatsNewAsync("3.10.0");
    }

    [Fact]
    public async Task RestoringAnOlderProfileDoesNotReplayDismissedNotes()
    {
        _window.IsVisible.Returns(true);
        _ui.ShowWhatsNewAsync("3.0.1").Returns(true);
        var profile = new Dictionary<string, object>();
        _settings.Values.Returns(profile);
        Launch("3.0.0");
        Launch("3.0.1");
        await _ui.Received(1).ShowWhatsNewAsync("3.0.1");

        profile.Clear();
        profile["LastSeenVersion"] = "3.0.0";
        Launch("3.0.1");

        await _ui.Received(1).ShowWhatsNewAsync("3.0.1");
    }

    [Fact]
    public async Task BackgroundUpdateWaitsForTheMainWindowAndRetriesAnUnshownDialogOnNextLaunch()
    {
        _ui.ShowWhatsNewAsync("3.0.1").Returns(false, true);
        Launch("3.0.0");
        Launch("3.0.1");
        _window.IsVisible.Returns(true);
        _window.IsMiniPlayerActive.Returns(true);
        _window.UIStateChanged += Raise.Event<Action>();
        await _ui.DidNotReceive().ShowWhatsNewAsync(Arg.Any<string>());

        _window.IsMiniPlayerActive.Returns(false);
        _window.UIStateChanged += Raise.Event<Action>();
        _window.UIStateChanged += Raise.Event<Action>();
        await _ui.Received(1).ShowWhatsNewAsync("3.0.1");

        Launch("3.0.1");
        await _ui.Received(2).ShowWhatsNewAsync("3.0.1");
    }
}
