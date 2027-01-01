using Microsoft.Extensions.DependencyInjection;
using Nagi.Core;
using Nagi.Core.Backup;
using Nagi.Core.Settings;
using Nagi.Presentation.Common;
using Nagi.Presentation.Insights;
using Nagi.Presentation.Lists;
using Nagi.Presentation.Lyrics;
using Nagi.Presentation.MusicServers;
using Nagi.Presentation.Navigation;
using Nagi.Presentation.Player;
using Nagi.Presentation.Playlists;
using Nagi.Presentation.Settings;
using Nagi.Presentation.Shell;
using Nagi.Presentation.Theme;

namespace Nagi.Presentation;

public static class PresentationServiceRegistration
{
    public static readonly IReadOnlyList<Setting> Settings =
    [
        .. Setting.DeclaredIn(typeof(ThemeSettings)), .. Setting.DeclaredIn(typeof(ShellSettings)),
        .. Setting.DeclaredIn(typeof(NavigationSettings)), .. Setting.DeclaredIn(typeof(PlayerSettings)),
        .. Setting.DeclaredIn(typeof(ListSettings))
    ];

    public static IServiceCollection AddNagiPresentation(this IServiceCollection services)
    {
        services.AddSettings(Settings);
        services.AddSingleton<IMusicNavigationService, MusicNavigationService>();
        services.AddSingleton<MusicServerPrompts>();
        services.AddSingleton<ThemeCoordinator>();
        services.AddSingleton<WindowBehavior>();
        services.AddSingleton<LaunchCoordinator>();
        services.AddSingleton<CrashReporter>();
        services.AddSingleton<Func<IAppDataReset>>(sp => () => sp.GetRequiredService<IAppDataReset>());

        services.AddSingleton<PlayerViewModel>();
        services.AddSingleton<GlobalOperationViewModel>();
        services.AddSingleton<TrayIconViewModel>();
        services.AddSingleton<SupportPromptViewModel>();
        services.AddSingleton<WhatsNewViewModel>();

        services.AddSingleton<LibraryViewModel>();
        services.AddSingleton<PlaylistViewModel>();
        services.AddSingleton<FolderViewModel>();
        services.AddSingleton<ArtistViewModel>();
        services.AddSingleton<AlbumViewModel>();
        services.AddSingleton<GenreViewModel>();
        services.AddSingleton<InsightsViewModel>();

        services.AddSingleton<AppearanceSettingsViewModel>();
        services.AddSingleton<AudioSettingsViewModel>();
        services.AddSingleton<LibrarySettingsViewModel>();
        services.AddSingleton<ScrobblingSettingsViewModel>();
        services.AddSingleton<RomanizationPacksSettingsViewModel>();
        services.AddSingleton<DataManagementSettingsViewModel>();
        services.AddSingleton<SettingsViewModel>();
        services.AddTransient<OnboardingViewModel>();

        services.AddScoped<AlbumViewViewModel>();
        services.AddScoped<ArtistViewViewModel>();
        services.AddScoped<GenreViewViewModel>();
        services.AddScoped<FolderSongListViewModel>();
        services.AddScoped<PlaylistSongListViewModel>();
        services.AddScoped<SmartPlaylistSongListViewModel>();
        services.AddScoped<LyricsPageViewModel>();
        services.AddScoped<SongInfoViewModel>();
        services.AddScoped<SmartPlaylistEditorViewModel>();
        services.AddScoped<MusicServerDialogViewModel>();

        return services;
    }
}
