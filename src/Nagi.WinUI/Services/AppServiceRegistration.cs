using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Dispatching;
using Nagi.Audio.Mpv;
using Nagi.Core;
using Nagi.Core.Platform;
using Nagi.Core.Playback;
using Nagi.Presentation.Common;
using Nagi.Presentation.Navigation;
using Nagi.Presentation.Shell;
using Nagi.Presentation.Theme;
using Nagi.Presentation;
using Nagi.WinUI.Controls;
using Nagi.WinUI.Pages;
using Nagi.WinUI.Popups;
using Nagi.WinUI.Services.Implementations;
using Serilog;

namespace Nagi.WinUI.Services;

public static class AppServiceRegistration
{
    public static IServiceCollection AddNagiApp(this IServiceCollection services, IConfiguration configuration,
        IPathConfiguration paths)
    {
        services.AddLogging(loggingBuilder => loggingBuilder.AddSerilog());
        services.AddSingleton(configuration);
        services.AddSingleton(paths);
        services.AddNagiCore();
        services.AddNagiPresentation();
        AddPlatformServices(services);
        AddShell(services);
        return services;
    }

    private static void AddPlatformServices(IServiceCollection services)
    {
        services.AddSingleton<ISettingsStore, ApplicationDataSettingsStore>();
        services.AddSingleton<ICredentialLockerService, CredentialLockerService>();
        services.AddSingleton<IAutoLaunchService, StartupTaskAutoLaunchService>();

        services.AddSingleton<IWindowService, WindowService>();
        services.AddSingleton<IUIService, UIService>();
        services.AddSingleton<IFilePicker, FilePicker>();
        services.AddSingleton<IExternalLauncher, ExternalLauncher>();
        services.AddSingleton<IDispatcherService, DispatcherService>();
        services.AddSingleton<IThemeService, ThemeService>();
        services.AddSingleton<ApplicationLifecycle>();
        services.AddSingleton<IApplicationLifecycle>(sp => sp.GetRequiredService<ApplicationLifecycle>());
        services.AddSingleton(_ => AppPackage.GetIdentity());
        services.AddSingleton<IAppPackage, AppPackage>();
        services.AddSingleton<NavigationService>();
        services.AddSingleton<INavigationService>(sp => sp.GetRequiredService<NavigationService>());
        services.AddSingleton<ITrayPopupService, TrayPopupService>();
        services.AddSingleton<ISystemMediaControls, SmtcMediaControls>();
        services.AddSingleton<IAudioPlayer, MpvAudioPlayer>();
        services.AddSingleton<ILoudnessAnalyzer, MpvLoudnessAnalyzer>();
        services.AddSingleton<TaskbarService>();
        services.AddSingleton<JumpListService>();
    }

    private static void AddShell(IServiceCollection services)
    {
        services.AddSingleton<MainWindow>();
        services.AddSingleton<DispatcherQueue>(sp => sp.GetRequiredService<MainWindow>().DispatcherQueue);
        services.AddSingleton<Func<MainPage>>(sp => () => ActivatorUtilities.CreateInstance<MainPage>(sp));
        services.AddSingleton<Func<OnboardingPage>>(sp => () => ActivatorUtilities.CreateInstance<OnboardingPage>(sp));
        services.AddSingleton<Func<MiniPlayerWindow>>(sp => () => ActivatorUtilities.CreateInstance<MiniPlayerWindow>(sp));
        services.AddSingleton<Func<TrayPopup>>(sp => () => ActivatorUtilities.CreateInstance<TrayPopup>(sp));
    }
}
