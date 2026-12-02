using Nagi.Core.Model;
using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Query.SqlExpressions;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Nagi.Core.Library;

namespace Nagi.Core.Data;

public class MusicDbContext : DbContext
{
    /// <summary>
    ///     How many values a query passes in one IN list; SQLite caps the parameters one statement can have.
    /// </summary>
    internal const int MaxParametersPerQuery = 500;

    private static readonly Data.Interceptors.DenormalizationInterceptor _interceptor = new();

    public MusicDbContext(DbContextOptions<MusicDbContext> options) : base(options)
    {
    }

    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
    {
        base.OnConfiguring(optionsBuilder);
        optionsBuilder.AddInterceptors(_interceptor, Interceptors.SqliteConnectionInterceptor.Instance);
    }

    public DbSet<Song> Songs { get; set; } = null!;
    public DbSet<Album> Albums { get; set; } = null!;
    public DbSet<Artist> Artists { get; set; } = null!;
    public DbSet<Folder> Folders { get; set; } = null!;
    public DbSet<Playlist> Playlists { get; set; } = null!;
    public DbSet<PlaylistSong> PlaylistSongs { get; set; } = null!;
    public DbSet<SongArtist> SongArtists { get; set; } = null!;
    public DbSet<AlbumArtist> AlbumArtists { get; set; } = null!;
    public DbSet<Genre> Genres { get; set; } = null!;
    public DbSet<ListenHistory> ListenHistory { get; set; } = null!;
    public DbSet<SmartPlaylist> SmartPlaylists { get; set; } = null!;
    public DbSet<SmartPlaylistRule> SmartPlaylistRules { get; set; } = null!;
    public DbSet<MusicServer> MusicServers { get; set; } = null!;

    public static async Task ApplyPendingMigrationsAsync(IDbContextFactory<MusicDbContext> contextFactory)
    {
        await using var dbContext = await contextFactory.CreateDbContextAsync().ConfigureAwait(false);
        // Migrating takes a lock and a transaction even when there is nothing to apply.
        var pending = await dbContext.Database.GetPendingMigrationsAsync().ConfigureAwait(false);
        if (pending.Any()) await dbContext.Database.MigrateAsync().ConfigureAwait(false);
    }

    [DbFunction("json_extract", IsBuiltIn = true)]
    public static string? JsonExtract(string? json, string path) => throw new NotSupportedException();

    /// <summary>The number <paramref name="text" /> starts with, or 0 when it starts with none; for queries only.</summary>
    public static double? ToNumber(string? text) => throw new NotSupportedException();

    // By name, so adding or reordering members can't change what saved rows mean.
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) =>
        configurationBuilder.Properties<Enum>().HaveConversion<string>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.HasDbFunction(typeof(SortKeyHelper).GetMethod(nameof(SortKeyHelper.Normalize))!).HasName("nagi_sort_key");

        modelBuilder.Entity<Song>(entity =>
        {
            entity.Property(s => s.Title).UseCollation("NOCASE");
            entity.Property(s => s.SortTitle).UseCollation("NOCASE");
            entity.Property(s => s.PrimaryArtistSortName).UseCollation("NOCASE");
            entity.Property(s => s.FilePath).UseCollation("NOCASE");
            entity.Property(s => s.DirectoryPath).UseCollation("NOCASE");

            entity.HasIndex(s => new { s.Title, s.PrimaryArtistName, s.Id });
            entity.HasIndex(s => new { s.SortTitle, s.PrimaryArtistSortName, s.Id });
            entity.HasIndex(s => s.ArtistName);
            entity.HasIndex(s => s.PrimaryArtistName);
            entity.HasIndex(s => s.PrimaryArtistSortName);
            entity.HasIndex(s => s.FilePath).IsUnique();
            entity.HasIndex(s => s.DirectoryPath);
            entity.HasIndex(s => s.AlbumId);
            entity.HasIndex(s => s.FolderId);
            entity.HasIndex(s => s.DateAddedToLibrary);
            entity.HasIndex(s => s.LastPlayedDate);
            entity.HasIndex(s => s.PlayCount);
            entity.HasIndex(s => s.IsLoved);
            entity.HasIndex(s => s.Year);
            entity.HasIndex(s => s.TotalListenTimeTicks);

            entity.HasIndex(s => new { s.AlbumId, s.DiscNumber, s.TrackNumber });

            entity.HasIndex(s => new { s.FolderId, s.DirectoryPath });

            entity.HasOne(s => s.Folder)
                .WithMany(f => f.Songs)
                .HasForeignKey(s => s.FolderId)
                .OnDelete(DeleteBehavior.NoAction);

            entity.HasMany(s => s.ListenHistory)
                .WithOne(lh => lh.Song)
                .HasForeignKey(lh => lh.SongId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasMany(s => s.Genres)
                .WithMany(g => g.Songs);

            entity.HasOne(s => s.EmbeddedLyrics)
                .WithOne()
                .HasForeignKey<EmbeddedLyrics>(l => l.SongId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<Album>(entity =>
        {
            entity.Property(a => a.Title).UseCollation("NOCASE");
            entity.Property(a => a.SortTitle).UseCollation("NOCASE");
            entity.Property(a => a.PrimaryArtistSortName).UseCollation("NOCASE");
            entity.HasIndex(a => a.Title);
            entity.HasIndex(a => a.SortTitle);
            entity.HasIndex(a => a.ArtistName);
            entity.HasIndex(a => a.PrimaryArtistName);
            entity.HasIndex(a => a.PrimaryArtistSortName);
            entity.HasIndex(a => a.Year);
        });

        modelBuilder.Entity<Artist>(entity =>
        {
            entity.Property(a => a.Name).UseCollation("NOCASE");
            entity.Property(a => a.SortName).UseCollation("NOCASE");
            entity.HasIndex(a => a.Name).IsUnique();
            entity.HasIndex(a => a.SortName);

            // Filtered index for the metadata-fetch background loop, which repeatedly
            // queries Artists.Where(a => a.MetadataLastCheckedUtc == null). Once most
            // artists are checked, the unfiltered scan returns nothing useful;
            // a partial index over the NULL rows turns the query O(matching rows).
            entity.HasIndex(a => a.MetadataLastCheckedUtc)
                .HasFilter("\"MetadataLastCheckedUtc\" IS NULL")
                .HasDatabaseName("IX_Artists_MetadataLastCheckedUtc_NullOnly");
        });

        modelBuilder.Entity<Genre>(entity =>
        {
            entity.Property(g => g.Name).UseCollation("NOCASE");
            entity.HasIndex(g => g.Name).IsUnique();
        });

        modelBuilder.Entity<ListenHistory>(entity =>
        {
            entity.HasIndex(lh => lh.SongId);
            entity.HasIndex(lh => lh.ListenTimestampUtc);
            entity.HasIndex(lh => lh.IsScrobbled);
            entity.HasIndex(lh => new { lh.ContextType, lh.ContextId });
            entity.HasIndex(lh => lh.EndReason);

            // Composite index for statistics range queries.
            // StatisticsService filters by ListenTimestampUtc, then aggregates SongId, EndReason,
            // IsEligibleForScrobbling, and ListenDurationTicks. This index allows SQLite to satisfy
            // the range filter and grouping without a full table scan.
            entity.HasIndex(lh => new { lh.ListenTimestampUtc, lh.SongId });
        });

        modelBuilder.Entity<Folder>(entity =>
        {
            entity.Property(f => f.Path).UseCollation("NOCASE");
            entity.HasIndex(f => f.Path).IsUnique();
            entity.HasIndex(f => f.ParentFolderId);

            entity.HasOne(f => f.ParentFolder)
                .WithMany(f => f.SubFolders)
                .HasForeignKey(f => f.ParentFolderId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<MusicServer>(entity =>
        {
            entity.Property(s => s.UserName).UseCollation("NOCASE");
            entity.HasOne(s => s.Folder)
                .WithOne(f => f.MusicServer)
                .HasForeignKey<MusicServer>(s => s.FolderId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<Playlist>(entity =>
        {
            entity.Property(p => p.Name).UseCollation("NOCASE");
            // Only Nagi's own playlists need unique names: a server's can match them, or another server's.
            entity.HasIndex(p => p.Name).IsUnique().HasFilter("\"ServerFolderId\" IS NULL");
            entity.HasIndex(p => new { p.ServerFolderId, p.RemoteId }).IsUnique();

            entity.HasOne(p => p.ServerFolder)
                .WithMany()
                .HasForeignKey(p => p.ServerFolderId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<PlaylistSong>(entity =>
        {
            entity.HasKey(ps => new { ps.PlaylistId, ps.SongId });

            entity.HasOne(ps => ps.Playlist)
                .WithMany(p => p.PlaylistSongs)
                .HasForeignKey(ps => ps.PlaylistId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(ps => ps.Song)
                .WithMany(s => s.PlaylistSongs)
                .HasForeignKey(ps => ps.SongId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasIndex(ps => new { ps.PlaylistId, ps.Order });
        });

        modelBuilder.HasDbFunction(() => ToNumber(default))
            .HasTranslation(arguments => new SqlUnaryExpression(ExpressionType.Convert, arguments[0], typeof(double), null));

        // LIKE folds only ASCII, so other text goes through the Unicode-aware lower() SqliteConnectionInterceptor registers.
        // That calls into .NET for every row, so ASCII text (one byte per character) skips it.
        modelBuilder.HasDbFunction(() => LikePatternHelper.Matches(default, default!))
            .HasTranslation(arguments =>
            {
                var (text, pattern) = (arguments[0], arguments[1]);
                var escape = new SqlConstantExpression(LikePatternHelper.EscapeCharacter, pattern.TypeMapping);
                var intMapping = new IntTypeMapping("INTEGER");
                var notAscii = new SqlBinaryExpression(ExpressionType.NotEqual,
                    new SqlFunctionExpression("length", [text], true, [true], typeof(int), intMapping),
                    new SqlFunctionExpression("octet_length", [text], true, [true], typeof(int), intMapping),
                    typeof(bool), new BoolTypeMapping("INTEGER"));
                var lowered = new SqlFunctionExpression("lower", [text], true, [true], typeof(string), text.TypeMapping);
                return new CaseExpression([new CaseWhenClause(notAscii, new LikeExpression(lowered, pattern, escape, null))],
                    new LikeExpression(text, pattern, escape, null));
            });

        modelBuilder.Entity<SmartPlaylist>(entity =>
        {
            entity.Property(sp => sp.Name).UseCollation("NOCASE");
            entity.HasIndex(sp => sp.Name).IsUnique();
        });

        modelBuilder.Entity<SmartPlaylistRule>(entity =>
        {
            entity.HasOne(r => r.SmartPlaylist)
                .WithMany(sp => sp.Rules)
                .HasForeignKey(r => r.SmartPlaylistId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasIndex(r => new { r.SmartPlaylistId, r.Order });
        });

        modelBuilder.Entity<SongArtist>(entity =>
        {
            entity.HasKey(sa => new { sa.SongId, sa.ArtistId });

            entity.HasOne(sa => sa.Song)
                .WithMany(s => s.SongArtists)
                .HasForeignKey(sa => sa.SongId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(sa => sa.Artist)
                .WithMany(a => a.SongArtists)
                .HasForeignKey(sa => sa.ArtistId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasIndex(sa => new { sa.SongId, sa.Order });
            entity.HasIndex(sa => sa.ArtistId);
        });

        modelBuilder.Entity<AlbumArtist>(entity =>
        {
            entity.HasKey(aa => new { aa.AlbumId, aa.ArtistId });

            entity.HasOne(aa => aa.Album)
                .WithMany(a => a.AlbumArtists)
                .HasForeignKey(aa => aa.AlbumId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(aa => aa.Artist)
                .WithMany(a => a.AlbumArtists)
                .HasForeignKey(aa => aa.ArtistId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasIndex(aa => new { aa.AlbumId, aa.Order });
            entity.HasIndex(aa => aa.ArtistId);
        });

        // SQLite stores no time zone, so a time reads back as Unspecified. Every stored time is UTC.
        var utc = new ValueConverter<DateTime, DateTime>(value => value, value => DateTime.SpecifyKind(value, DateTimeKind.Utc));
        foreach (var property in modelBuilder.Model.GetEntityTypes().SelectMany(entity => entity.GetProperties())
                     .Where(property => property.ClrType == typeof(DateTime) || property.ClrType == typeof(DateTime?)))
            property.SetValueConverter(utc);
    }

}
