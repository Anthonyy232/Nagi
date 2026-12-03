using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Nagi.Core.Data;
using Nagi.Core.Model;

namespace Nagi.Core.Tests.Utils;

public class DbContextFactoryTestHelper : IDisposable
{
    private readonly SqliteConnection? _connection;
    private readonly string? _databasePath;

    public DbContextFactoryTestHelper(bool useFileDatabase = false)
    {
        DbContextOptions<MusicDbContext> options;
        if (useFileDatabase)
        {
            _databasePath = Path.Combine(Path.GetTempPath(), $"nagi-tests-{Guid.NewGuid():N}.db");
            options = new DbContextOptionsBuilder<MusicDbContext>()
                .UseSqlite(new SqliteConnectionStringBuilder { DataSource = _databasePath, Pooling = false }.ToString())
                .Options;
        }
        else
        {
            // A connection per context, as in the app: EF registers its SQL functions on each, which SQLite refuses
            // during another context's query. This connection keeps the database alive.
            var connectionString = new SqliteConnectionStringBuilder
            {
                DataSource = $"nagi-tests-{Guid.NewGuid():N}",
                Mode = SqliteOpenMode.Memory,
                Cache = SqliteCacheMode.Shared
            }.ToString();
            _connection = new SqliteConnection(connectionString);
            _connection.Open();
            options = new DbContextOptionsBuilder<MusicDbContext>()
                .UseSqlite(connectionString)
                .Options;
        }

        using (var context = new MusicDbContext(options))
        {
            context.Database.EnsureCreated();
        }

        ContextFactory = new TestDbContextFactory(options);
    }

    public IDbContextFactory<MusicDbContext> ContextFactory { get; }

    /// <summary>One playlist whose songs carry these orders, in turn.</summary>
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
        _connection?.Dispose();
        if (_databasePath is not null)
        {
            File.Delete(_databasePath);
            File.Delete($"{_databasePath}-wal");
            File.Delete($"{_databasePath}-shm");
        }
    }

    private sealed class TestDbContextFactory(DbContextOptions<MusicDbContext> options) : IDbContextFactory<MusicDbContext>
    {
        public MusicDbContext CreateDbContext() => new(options);
    }
}
