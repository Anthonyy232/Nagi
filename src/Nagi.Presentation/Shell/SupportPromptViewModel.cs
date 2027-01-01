using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Nagi.Core.Platform;
using Nagi.Core.Settings;
using Nagi.Presentation.Common;
using Nagi.Presentation.Navigation;
using Nagi.Presentation.Resources;

namespace Nagi.Presentation.Shell;

public partial class SupportPromptViewModel : ObservableObject
{
    public const int LaunchesBeforeAsking = 5;

    private readonly SettingsService _settings;
    private readonly IExternalLauncher _launcher;
    private readonly Uri _page;

    public SupportPromptViewModel(SettingsService settings, IExternalLauncher launcher, IAppPackage package)
    {
        _settings = settings;
        _launcher = launcher;

        var review = package.StoreReview;
        _page = review?.Page ?? new Uri(AppLinks.Repository);
        Message = review?.Message ?? Strings.SupportPrompt_Message_GitHub;
        ActionText = review?.ActionText ?? Strings.SupportPrompt_Action_GitHub;

        var launches = settings.Get(ShellSettings.SupportPromptLaunches);
        if (launches < LaunchesBeforeAsking) settings.Set(ShellSettings.SupportPromptLaunches, ++launches);
        IsOpen = launches >= LaunchesBeforeAsking && !settings.Get(ShellSettings.SupportPromptAnswered);
    }

    public string Message { get; }
    public string ActionText { get; }

    [ObservableProperty] public partial bool IsOpen { get; private set; }

    [RelayCommand]
    private Task OpenPageAsync()
    {
        Dismiss();
        return _launcher.OpenUriAsync(_page);
    }

    [RelayCommand]
    private void Dismiss()
    {
        IsOpen = false;
        _settings.Set(ShellSettings.SupportPromptAnswered, true);
    }
}
