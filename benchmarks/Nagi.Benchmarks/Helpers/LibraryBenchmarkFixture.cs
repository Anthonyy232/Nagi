using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Nagi.Core.Artwork;
using Nagi.Core.Data;
using Nagi.Core.Library;
using Nagi.Core.Metadata;
using Nagi.Core.OnlineProviders.Pipelines;
using Nagi.Core.Platform;
using Nagi.Core.Playback;
using Nagi.Core.Playlists;
using Nagi.Core.Scanning;
using Nagi.Core.Settings;
using NSubstitute;

namespace Nagi.Benchmarks.Helpers;

internal sealed class LibraryBenchmarkFixture : IDisposable
{
    private readonly ServiceProvider _services;

    public string RootPath { get; } = Directory.CreateTempSubdirectory("NagiBenchmarks-").FullName;
    public string DatabasePath => Path.Combine(RootPath, "test.db");
    public IDbContextFactory<MusicDbContext> ContextFactory { get; }
    public LibraryReader Reader { get; }
    public LibraryFolderService Folders { get; }
    public SmartPlaylistService SmartPlaylists { get; }

    public LibraryBenchmarkFixture()
    {
        var services = new ServiceCollection();

        services.AddDbContextFactory<MusicDbContext>(options =>
            options.UseSqlite(new SqliteConnectionStringBuilder { DataSource = DatabasePath, Pooling = false }.ToString()));

        services.AddSingleton<IFileSystemService, FileSystemService>();
        services.AddSingleton<IPathConfiguration>(_ =>
        {
            var pathConfig = Substitute.For<IPathConfiguration>();
            pathConfig.AlbumArtCachePath.Returns(Path.Combine(RootPath, "Art"));
            pathConfig.ArtistImageCachePath.Returns(Path.Combine(RootPath, "Artists"));
            pathConfig.LrcCachePath.Returns(Path.Combine(RootPath, "Lrc"));
            return pathConfig;
        });

        services.AddSingleton<IImageProcessor, ImageSharpProcessor>();
        services.AddSingleton<IArtistMetadataService>(Substitute.For<IArtistMetadataService>());
        services.AddSingleton<IAlbumCoverService>(Substitute.For<IAlbumCoverService>());

        services.AddSingleton<ISettingsStore, MemorySettingsStore>();
        services.AddSingleton<SettingsService>();

        services.AddSingleton<IReplayGainService>(Substitute.For<IReplayGainService>());
        services.AddSingleton(new ProviderPipelineProvider([], NullLogger<ProviderPipelineProvider>.Instance));
        services.AddSingleton<IMetadataService, AtlMetadataService>();
        services.AddSingleton<ILibraryReader, LibraryReader>();
        services.AddSingleton<LibraryNotifier>();
        services.AddSingleton<LibraryWriteLock>();
        services.AddSingleton<LibraryArtwork>();
        services.AddSingleton<IArtworkService, ArtworkService>();
        services.AddSingleton<LibraryImporter>();
        services.AddSingleton<LibraryFolderService>();
        services.AddHttpClient();
        services.AddLogging(b => b.AddProvider(NullLoggerProvider.Instance));

        _services = services.BuildServiceProvider();

        ContextFactory = _services.GetRequiredService<IDbContextFactory<MusicDbContext>>();
        using var context = ContextFactory.CreateDbContext();
        context.Database.EnsureCreated();

        Reader = (LibraryReader)_services.GetRequiredService<ILibraryReader>();
        Folders = _services.GetRequiredService<LibraryFolderService>();
        SmartPlaylists = ActivatorUtilities.CreateInstance<SmartPlaylistService>(_services);
    }

    public void Dispose()
    {
        _services.Dispose();
        if (Directory.Exists(RootPath)) Directory.Delete(RootPath, recursive: true);
    }

    private sealed class MemorySettingsStore : ISettingsStore
    {
        public IDictionary<string, object> Values { get; } = new Dictionary<string, object>();
    }
}
