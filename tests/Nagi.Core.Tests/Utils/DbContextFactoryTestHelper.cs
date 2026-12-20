using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Nagi.Core.Data;
using Nagi.Core.Model;

namespace Nagi.Core.Tests.Utils;

public class DbContextFactoryTestHelper : IDisposable
{
    private readonly SqliteConnection? _connection;
    private readonly string? _databasePath;
    private readonly ServiceProvider _services;

    public DbContextFactoryTestHelper(bool useFileDatabase = false)
    {
        string connectionString;
        if (useFileDatabase)
        {
            _databasePath = Path.Combine(Path.GetTempPath(), $"nagi-tests-{Guid.NewGuid():N}.db");
            connectionString = new SqliteConnectionStringBuilder { DataSource = _databasePath, Pooling = false }.ToString();
        }
        else
        {
            // A connection per context, as in the app: EF registers its SQL functions on each, which SQLite refuses
            // during another context's query. This connection keeps the database alive.
            connectionString = new SqliteConnectionStringBuilder
            {
                DataSource = $"nagi-tests-{Guid.NewGuid():N}",
                Mode = SqliteOpenMode.Memory,
                Cache = SqliteCacheMode.Shared
            }.ToString();
            _connection = new SqliteConnection(connectionString);
            _connection.Open();
        }

        _services = new ServiceCollection().AddMusicDatabase(_ => connectionString).BuildServiceProvider();
        ContextFactory = _services.GetRequiredService<IDbContextFactory<MusicDbContext>>();
        using var context = ContextFactory.CreateDbContext();
        context.Database.EnsureCreated();
    }

    public IDbContextFactory<MusicDbContext> ContextFactory { get; }

    public async Task<(Playlist Playlist, Song[] Songs)> SeedPlaylistAsync(params double[] orders)
    {
        var folder = new Folder { Name = "Music", Path = @"C:\Music" };
        var songs = orders.Select((_, i) => new Song
        {
            Title = $"Song {i}",
            FilePath = $@"C:\Music\{i}.mp3",
            DirectoryPath = folder.Path,
            Folder = folder,
            TrackNumber = orders.Length - i,
            Grouping = "Group"
        }).ToArray();
        var playlist = new Playlist { Name = "Test", DateModified = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc) };
        await using var context = ContextFactory.CreateDbContext();
        context.PlaylistSongs.AddRange(songs.Select((song, i) => new PlaylistSong { Playlist = playlist, Song = song, Order = orders[i] }));
        await context.SaveChangesAsync();
        return (playlist, songs);
    }

    public void Dispose()
    {
        _services.Dispose();
        _connection?.Dispose();
        if (_databasePath is not null)
        {
            File.Delete(_databasePath);
            File.Delete($"{_databasePath}-wal");
            File.Delete($"{_databasePath}-shm");
        }
    }
}
