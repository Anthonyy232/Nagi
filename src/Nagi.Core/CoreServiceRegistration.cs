using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Nagi.Core.Artwork;
using Nagi.Core.Backup;
using Nagi.Core.Data;
using Nagi.Core.Library;
using Nagi.Core.Listening;
using Nagi.Core.Lyrics;
using Nagi.Core.Lyrics.Romanization;
using Nagi.Core.Metadata;
using Nagi.Core.MusicServers;
using Nagi.Core.OnlineProviders;
using Nagi.Core.OnlineProviders.Pipelines;
using Nagi.Core.Platform;
using Nagi.Core.Playback;
using Nagi.Core.Playlists;
using Nagi.Core.Presence;
using Nagi.Core.Scanning;
using Nagi.Core.Scrobbling;
using Nagi.Core.Settings;

namespace Nagi.Core;

public static class CoreServiceRegistration
{
    public static readonly IReadOnlyList<Setting> Settings =
    [
        .. Setting.DeclaredIn(typeof(PlaybackSettings)), .. Setting.DeclaredIn(typeof(LibrarySettings)),
        .. Setting.DeclaredIn(typeof(LyricsSettings)), .. Setting.DeclaredIn(typeof(OnlineProviderSettings)),
        .. Setting.DeclaredIn(typeof(PresenceSettings)), .. Setting.DeclaredIn(typeof(ScrobblingSettings))
    ];

    internal static IServiceCollection AddMusicDatabase(this IServiceCollection services, Func<IServiceProvider, string> connectionString) =>
        services.AddPooledDbContextFactory<MusicDbContext>((provider, options) =>
        {
            options.UseSqlite(connectionString(provider));
            MusicDbContext.Configure(options);
        }, poolSize: 8);

    public static IServiceCollection AddNagiCore(this IServiceCollection services)
    {
        services.AddMusicDatabase(provider => new SqliteConnectionStringBuilder
        {
            DataSource = provider.GetRequiredService<IPathConfiguration>().DatabasePath
        }.ToString());

        services.AddSingleton<SettingsService>();
        services.AddSettings(Settings);
        services.AddSingleton<IFileSystemService, FileSystemService>();
        services.AddSingleton<ILibraryReader, LibraryReader>();
        services.AddSingleton<PlaylistService>();
        services.AddSingleton<IPlaylistService>(sp => sp.GetRequiredService<PlaylistService>());
        services.AddSingleton<LibraryNotifier>();
        services.AddSingleton<ILibraryNotifier>(sp => sp.GetRequiredService<LibraryNotifier>());
        services.AddSingleton<LibraryWriteLock>();
        services.AddSingleton<LibraryArtwork>();
        services.AddSingleton<IArtworkService, ArtworkService>();
        services.AddSingleton<LibraryImporter>();
        services.AddSingleton<ILibraryFolderService, LibraryFolderService>();
        services.AddSingleton<ILibraryReset, LibraryReset>();
        services.AddSingleton<IListeningService, ListeningService>();
        services.AddSingleton<IServerLibrarySync, ServerLibrarySync>();
        services.AddSingleton<LibraryFolderWatcher>();

        services.AddSingleton<IPlaybackStateStore, PlaybackStateStore>();
        services.AddSingleton<IMusicPlaybackService, MusicPlaybackService>();
        services.AddSingleton<IEqualizerService, EqualizerService>();
        services.AddSingleton<ScrobbleCoordinator>();
        services.AddSingleton<IImageProcessor, ImageSharpProcessor>();
        services.AddSingleton<IMetadataService, AtlMetadataService>();
        services.AddSingleton<ILrcService, LrcService>();

        services.AddSingleton<IApiKeyService, ApiKeyService>();

        services.AddSingleton(sp => new ProviderPipelineProvider(ProviderCatalog.Policies,
            sp.GetRequiredService<ILogger<ProviderPipelineProvider>>()));

        services.AddSingleton<IMusicBrainzService, MusicBrainzService>();
        services.AddSingleton<IFanartTvService, FanartTvService>();
        services.AddSingleton<ITheAudioDbService, TheAudioDbService>();
        services.AddSingleton<IDeezerService, DeezerService>();
        services.AddSingleton<IWikipediaService, WikipediaService>();
        services.AddSingleton<ICoverArtArchiveService, CoverArtArchiveService>();
        services.AddSingleton<IAppleMusicService, AppleMusicService>();
        services.AddSingleton<IArtistMetadataService, ArtistMetadataService>();
        services.AddSingleton<IAlbumCoverService, AlbumCoverService>();
        services.AddSingleton<LastFmClient>();
        services.AddSingleton<LastFmAccount>();
        services.AddSingleton<ILastFmAccount>(sp => sp.GetRequiredService<LastFmAccount>());
        services.AddSingleton<IListenSubmitter, LastFmScrobbler>();
        services.AddSingleton<ListenBrainzScrobblerService>();
        services.AddSingleton<IListenBrainzScrobblerService>(sp => sp.GetRequiredService<ListenBrainzScrobblerService>());
        services.AddSingleton<IListenBrainzAccount, ListenBrainzAccount>();
        services.AddSingleton<IListenSubmitter>(sp => sp.GetRequiredService<ListenBrainzScrobblerService>());
        services.AddSingleton<DiscordPresenceService>();
        services.AddSingleton<MusicServerService>();
        services.AddSingleton<IMusicServerService>(sp => sp.GetRequiredService<MusicServerService>());
        services.AddSingleton<IListenSubmitter>(sp => sp.GetRequiredService<MusicServerService>());
        services.AddSingleton<ISmartPlaylistService, SmartPlaylistService>();
        services.AddSingleton<ILyricsProvider, LrcLibService>();
        services.AddSingleton<ILyricsProvider, NetEaseLyricsService>();
        services.AddSingleton<IRomanizationProvider, JapaneseRomanizationProvider>();
        services.AddSingleton<IRomanizationProvider, DevanagariRomanizationProvider>();
        services.AddSingleton<IRomanizationProvider, KoreanRomanizationProvider>();
        services.AddSingleton<IRomanizationCatalogVerifier, EcdsaRomanizationCatalogVerifier>();
        services.AddSingleton<IRomanizationPackManager, RomanizationPackManager>();
        services.AddSingleton<ILyricRomanizationService, LyricRomanizationService>();
        services.AddSingleton<IPlaylistExportService, M3uPlaylistExportService>();
        services.AddSingleton<IBackupRestoreService, BackupRestoreService>();
        services.AddSingleton<IAppDataReset, AppDataReset>();
        services.AddSingleton<IStatisticsService, StatisticsService>();

        services.AddSingleton<IReplayGainService, ReplayGainService>();

        AddHttpClients(services);
        return services;
    }

    public static IServiceCollection AddSettings(this IServiceCollection services, IEnumerable<Setting> settings)
    {
        foreach (var setting in settings) services.AddSingleton(setting);
        return services;
    }

    private static void AddHttpClients(IServiceCollection services)
    {
        services.ConfigureHttpClientDefaults(builder =>
            builder.ConfigureHttpClient((provider, client) => client.DefaultRequestHeaders.UserAgent.ParseAdd(
                ProviderUserAgent.For(provider.GetRequiredService<AppIdentity>().Version))));
        services.AddHttpClient("")
            .ConfigureHttpClient(client => client.Timeout = TimeSpan.FromSeconds(20))
            .ConfigurePrimaryHttpMessageHandler(() =>
            {
                var handler = CreateHandler();
                handler.KeepAlivePingPolicy = HttpKeepAlivePingPolicy.Always;
                handler.KeepAlivePingDelay = TimeSpan.FromSeconds(30);
                handler.KeepAlivePingTimeout = TimeSpan.FromSeconds(5);
                return handler;
            });

        services.AddHttpClient(LastFmClient.HttpClientName)
            .ConfigureHttpClient(client => client.Timeout = TimeSpan.FromSeconds(20))
            .ConfigurePrimaryHttpMessageHandler(CreateScrobblingHandler)
            .RemoveAllLoggers();

        services.AddHttpClient(ListenBrainzScrobblerService.HttpClientName)
            .ConfigureHttpClient(client => client.Timeout = TimeSpan.FromSeconds(20))
            .ConfigurePrimaryHttpMessageHandler(CreateScrobblingHandler);

        services.AddHttpClient(MusicServerService.HttpClientName)
            .ConfigureHttpClient(client => client.Timeout = TimeSpan.FromSeconds(30))
            .ConfigurePrimaryHttpMessageHandler(CreateHandler)
            .RemoveAllLoggers();

        services.AddHttpClient(ArtworkService.ImageHttpClientName)
            .ConfigureHttpClient(client => client.Timeout = TimeSpan.FromSeconds(30))
            .ConfigurePrimaryHttpMessageHandler(CreateHandler);
    }

    private static SocketsHttpHandler CreateScrobblingHandler()
    {
        var handler = CreateHandler();
        handler.AllowAutoRedirect = false;
        return handler;
    }

    // Clients live as long as the app, so pooled connections are recycled to pick up DNS changes.
    private static SocketsHttpHandler CreateHandler() => new()
    {
        AutomaticDecompression = System.Net.DecompressionMethods.GZip | System.Net.DecompressionMethods.Brotli,
        PooledConnectionLifetime = TimeSpan.FromMinutes(2),
        ConnectTimeout = TimeSpan.FromSeconds(10)
    };
}
