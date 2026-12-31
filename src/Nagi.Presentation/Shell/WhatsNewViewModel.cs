using CommunityToolkit.Mvvm.Input;
using Nagi.Core.Platform;
using Nagi.Core.Settings;
using Nagi.Presentation.Common;

namespace Nagi.Presentation.Shell;

public partial class WhatsNewViewModel(
    SettingsService settings, IAppInfoService appInfo, IUIService ui, IWindowService window)
{
    private readonly string _version = appInfo.GetAppVersion();

    public void OnShellLoaded()
    {
        var previous = settings.Get(ShellSettings.LastSeenVersion);
        if (!Version.TryParse(previous, out var seen))
            settings.Set(ShellSettings.LastSeenVersion, _version);
        else if (seen < Version.Parse(_version))
        {
            window.UIStateChanged += ShowWhenVisible;
            ShowWhenVisible();
        }
    }

    private void ShowWhenVisible()
    {
        if (!window.IsVisible || window.IsMinimized || window.IsMiniPlayerActive || window.IsExiting) return;
        window.UIStateChanged -= ShowWhenVisible;
        ShowCommand.Execute(null);
    }

    [RelayCommand]
    private async Task ShowAsync()
    {
        if (await ui.ShowWhatsNewAsync(_version))
            settings.Set(ShellSettings.LastSeenVersion, _version);
    }
}
