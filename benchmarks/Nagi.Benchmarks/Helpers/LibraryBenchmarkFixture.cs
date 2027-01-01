using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Nagi.Core;
using Nagi.Core.Artwork;
using Nagi.Core.Data;
using Nagi.Core.Library;
using Nagi.Core.Listening;
using Nagi.Core.Metadata;
using Nagi.Core.Model;
using Nagi.Core.MusicServers;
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
    public const string SeedDirectoryVariable = "NAGI_BENCHMARK_SEEDS";
    public const string GuestArtistName = "Guest Artist Needle";
    private readonly ServiceProvider _services;

    public string RootPath { get; } = Directory.CreateTempSubdirectory("NagiBenchmarks-").FullName;
    private string DatabasePath => Path.Combine(RootPath, "test.db");
    public IDbContextFactory<MusicDbContext> ContextFactory { get; }
    public LibraryReader Reader { get; }
    public LibraryFolderService Folders { get; }
    public SmartPlaylistService SmartPlaylists { get; }
    public PlaylistService Playlists { get; }
    public ListeningService Listening { get; }
    public LibraryWriteLock WriteLock => _services.GetRequiredService<LibraryWriteLock>();
    public SettingsService Settings => _services.GetRequiredService<SettingsService>();

    public LibraryBenchmarkFixture(IFileSystemService? fileSystem = null)
    {
        var services = new ServiceCollection();

        services.AddMusicDatabase(_ => ConnectionString(DatabasePath));

        services.AddSingleton<IFileSystemService>(fileSystem ?? new FileSystemService());
        services.AddSingleton<IPathConfiguration>(_ => new PathConfiguration(Path.Combine(RootPath, "AppData")));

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
        Reader = (LibraryReader)_services.GetRequiredService<ILibraryReader>();
        Folders = _services.GetRequiredService<LibraryFolderService>();
        SmartPlaylists = ActivatorUtilities.CreateInstance<SmartPlaylistService>(_services);
        Playlists = ActivatorUtilities.CreateInstance<PlaylistService>(_services, _services.GetRequiredService<LibraryNotifier>());
        Listening = ActivatorUtilities.CreateInstance<ListeningService>(_services);
    }

    public void CreateDatabase()
    {
        using var context = ContextFactory.CreateDbContext();
        context.Database.EnsureCreated();
    }

    public ServerLibrarySync CreateServerSync() =>
        ActivatorUtilities.CreateInstance<ServerLibrarySync>(_services, Playlists, Substitute.For<IArtworkService>());

    public async Task CreateQueryLibraryAsync(int songCount)
    {
        var seeds = Environment.GetEnvironmentVariable(SeedDirectoryVariable);
        var seedPath = seeds is null ? null : Path.Combine(seeds, $"Query{songCount}.db");
        if (File.Exists(seedPath))
        {
            Copy(seedPath, DatabasePath);
            return;
        }

        CreateDatabase();
        await SeedLibraryAsync(songCount);
        if (seedPath is null) return;
        var stagingPath = Path.Combine(RootPath, "seed.db");
        Copy(DatabasePath, stagingPath);
        try
        {
            File.Move(stagingPath, seedPath);
        }
        catch (IOException) when (File.Exists(seedPath))
        {
            File.Delete(stagingPath);
        }
    }

    private async Task SeedLibraryAsync(int songCount)
    {
        var folder = new Folder { Name = "Benchmark Library", Path = RootPath };
        var artists = Enumerable.Range(0, songCount / 50)
            .Select(index => new Artist { Name = $"Artist {index:D4}" }).ToArray();
        var guest = new Artist { Name = GuestArtistName };
        var genres = new[] { new Genre { Name = "Rock" }, new Genre { Name = "Jazz" } };
        var playlist = new SmartPlaylist
        {
            Name = "Played favorites",
            MatchAllRules = true,
            Rules =
            [
                new() { Field = SmartPlaylistField.IsLoved, Operator = SmartPlaylistOperator.IsTrue },
                new() { Field = SmartPlaylistField.PlayCount, Operator = SmartPlaylistOperator.GreaterThan, Value = "5", Order = 1 }
            ]
        };

        await using (var context = await ContextFactory.CreateDbContextAsync())
        {
            context.AddRange(folder, guest, playlist);
            context.Artists.AddRange(artists);
            context.Genres.AddRange(genres);
            await context.SaveChangesAsync();
        }

        var lyrics = new string('l', 4096);
        var imported = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        const int batchSize = 1000;
        for (var start = 0; start < songCount; start += batchSize)
        {
            await using var context = await ContextFactory.CreateDbContextAsync();
            var batchArtists = artists.Skip(start / 50).Take(batchSize / 50)
                .Select(artist => new Artist { Id = artist.Id, Name = artist.Name }).ToArray();
            var batchGuest = new Artist { Id = guest.Id, Name = guest.Name };
            var batchGenres = genres.Select(genre => new Genre { Id = genre.Id, Name = genre.Name }).ToArray();
            context.AttachRange(batchArtists);
            context.Attach(batchGuest);
            context.AttachRange(batchGenres);
            var albums = Enumerable.Range(start / 10, batchSize / 10).Select(index => new Album
            {
                Title = $"Album {index:D5}",
                AlbumArtists = [new() { Artist = batchArtists[(index - start / 10) / 5], Order = 0 }]
            }).ToArray();
            context.Albums.AddRange(albums);

            for (var index = start; index < start + batchSize; index++)
            {
                var artist = batchArtists[(index - start) / 50];
                var album = albums[(index - start) / 10];
                var directory = Path.Combine(RootPath, artist.Name, album.Title);
                var song = new Song
                {
                    Title = $"Track {index:D6}",
                    FolderId = folder.Id,
                    Album = album,
                    FilePath = Path.Combine(directory, $"Track {index:D6}.mp3"),
                    DirectoryPath = directory,
                    FileCreatedDate = imported.AddSeconds(-index),
                    FileModifiedDate = imported.AddDays(-(index / 10)),
                    Duration = TimeSpan.FromMilliseconds(120_000 + index * 137 % 120_000),
                    Bpm = index % 4 == 0 ? 80 + index * 67 % 121 : null,
                    LastPlayedDate = index % 5 == 1 ? imported.AddSeconds(-index) : null,
                    Year = 1980 + index % 40,
                    TrackNumber = index % 10 + 1,
                    PlayCount = index % 20,
                    IsLoved = index % 10 == 0,
                    EmbeddedLyrics = index % 5 == 0 ? new() { Text = lyrics } : null,
                    Genres = [batchGenres[index % 2]],
                    SongArtists = [new() { Artist = artist, Order = 0 }]
                };
                if (index % 100 == 0)
                    song.SongArtists.Add(new SongArtist { Artist = batchGuest, Order = 1 });
                context.Songs.Add(song);
            }
            await context.SaveChangesAsync();
        }
    }

    public void Dispose()
    {
        _services.Dispose();
        if (Directory.Exists(RootPath)) Directory.Delete(RootPath, recursive: true);
    }

    private static string ConnectionString(string path, SqliteOpenMode mode = SqliteOpenMode.ReadWriteCreate) =>
        new SqliteConnectionStringBuilder { DataSource = path, Mode = mode, Pooling = false }.ToString();

    private static void Copy(string source, string destination)
    {
        using var from = new SqliteConnection(ConnectionString(source, SqliteOpenMode.ReadOnly));
        using var to = new SqliteConnection(ConnectionString(destination));
        from.Open();
        to.Open();
        from.BackupDatabase(to);
    }

    private sealed class MemorySettingsStore : ISettingsStore
    {
        public IDictionary<string, object> Values { get; } = new Dictionary<string, object>();
        public string? LastSeenVersion { get; set; }
    }
}
