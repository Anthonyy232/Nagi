using Nagi.Core.Model;
using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Query.SqlExpressions;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Nagi.Core.Library;
using System.Diagnostics.CodeAnalysis;

namespace Nagi.Core.Data;

public class MusicDbContext : DbContext
{
    private static readonly Data.Interceptors.DenormalizationInterceptor _interceptor = new();

    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = Data.EfCoreTrimming.ModelIsKept)]
    public MusicDbContext(DbContextOptions<MusicDbContext> options) : base(options)
    {
    }

    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
    {
        if (!optionsBuilder.Options.IsFrozen) Configure(optionsBuilder);
    }

    internal static void Configure(DbContextOptionsBuilder optionsBuilder)
    {
        optionsBuilder.AddInterceptors(_interceptor, Interceptors.SqliteConnectionInterceptor.Instance);
        optionsBuilder.UseSqlite(sqlite => sqlite.UseParameterizedCollectionMode(ParameterTranslationMode.Parameter));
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

    public static double? ToNumber(string? text) => throw new NotSupportedException();

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) =>
        configurationBuilder.Properties<Enum>().HaveConversion<string>();

    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = Data.EfCoreTrimming.BuilderExpressionsAreKept)]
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

            entity.HasIndex(s => new { s.Title, s.PrimaryArtistName, s.Id, s.DurationTicks });
            entity.HasIndex(s => new { s.SortTitle, s.PrimaryArtistSortName, s.Id, s.Title, s.ArtistName, s.Year, s.AlbumId })
                .HasDatabaseName("IX_Songs_TitleSearch");
            entity.HasIndex(s => s.PrimaryArtistName);
            entity.HasIndex(s => s.PrimaryArtistSortName);
            entity.HasIndex(s => s.FilePath).IsUnique();
            entity.HasIndex(s => s.FileCreatedDate);
            entity.HasIndex(s => s.FileModifiedDate);
            entity.HasIndex(s => s.DurationTicks);
            entity.HasIndex(s => s.DateAddedToLibrary);
            entity.HasIndex(s => new { s.LastPlayedDate, s.PrimaryArtistSortName });
            entity.HasIndex(s => new { s.PlayCount, s.PrimaryArtistSortName });
            entity.HasIndex(s => new { s.Bpm, s.PrimaryArtistSortName });
            entity.HasIndex(s => new { s.PlayCount, s.IsLoved }).HasFilter("\"IsLoved\"");
            entity.HasIndex(s => s.Year);
            entity.HasIndex(s => new { s.AlbumId, s.DiscNumber, s.TrackNumber });
            entity.HasIndex(s => new { s.FolderId, s.DirectoryPath });
            entity.HasIndex(s => s.FolderId).HasDatabaseName("IX_Songs_PendingFavorites").HasFilter("\"IsLovedSyncPending\"");
            entity.HasIndex(s => s.Id).IsUnique().HasDatabaseName("IX_Songs_ServerSongs").HasFilter("\"RemoteId\" IS NOT NULL");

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
            entity.HasIndex(lh => lh.ListenTimestampUtc);
            entity.HasIndex(lh => new { lh.SongId, lh.IsEligibleForScrobbling, lh.EndReason, lh.ListenDurationTicks })
                .HasDatabaseName("IX_ListenHistory_SongStats");
            entity.HasIndex(lh => new { lh.ContextType, lh.ContextId, lh.IsEligibleForScrobbling, lh.EndReason })
                .HasDatabaseName("IX_ListenHistory_ContextStats");
            entity.HasIndex(lh => lh.ListenTimestampUtc, "IX_ListenHistory_PendingServer")
                .HasFilter("\"IsEligibleForScrobbling\" AND NOT \"IsSubmittedToServer\"");
            entity.HasIndex(lh => lh.ListenTimestampUtc, "IX_ListenHistory_PendingListenBrainz")
                .HasFilter("\"IsEligibleForScrobbling\" AND NOT \"IsSubmittedToListenBrainz\"");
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

        // LIKE folds only ASCII. The Unicode-aware lower() SqliteConnectionInterceptor registers calls into .NET per row,
        // so only text with more bytes than characters takes it.
        modelBuilder.HasDbFunction(() => LikePatternHelper.Matches(default, default!))
            .HasTranslation(arguments =>
            {
                var (text, pattern) = (arguments[0], arguments[1]);
                var escape = new SqlConstantExpression(LikePatternHelper.EscapeCharacter, pattern.TypeMapping);
                var boolMapping = new BoolTypeMapping("INTEGER");
                SqlFunctionExpression Filter(bool alternate) =>
                    new("nagi_lower_filter", [pattern, new SqlConstantExpression(alternate, boolMapping)],
                        true, [false, false], typeof(string), pattern.TypeMapping);

                SqlFunctionExpression Contains(SqlExpression filter) =>
                    new("glob", [filter, text], true, [true, true], typeof(bool), boolMapping);

                SqlUnaryExpression Available(SqlExpression filter) =>
                    new(ExpressionType.NotEqual, filter, typeof(bool), boolMapping);

                var filter = Filter(false);
                var alternate = Filter(true);
                var second = new SqlBinaryExpression(ExpressionType.AndAlso, Available(alternate), Contains(alternate), typeof(bool), boolMapping);
                var found = new SqlBinaryExpression(ExpressionType.OrElse, Contains(filter), second, typeof(bool), boolMapping);
                var fold = new SqlBinaryExpression(ExpressionType.AndAlso, Available(filter), found, typeof(bool), boolMapping);
                var lowered = new SqlFunctionExpression("lower", [text], true, [true], typeof(string), text.TypeMapping);
                return new CaseExpression([new CaseWhenClause(fold, new LikeExpression(lowered, pattern, escape, null))],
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

            entity.HasIndex(aa => aa.ArtistId);
        });

        // SQLite stores no time zone, so a time reads back as Unspecified. Every stored time is UTC.
        var utc = new ValueConverter<DateTime, DateTime>(value => value, value => DateTime.SpecifyKind(value, DateTimeKind.Utc));
        foreach (var property in modelBuilder.Model.GetEntityTypes().SelectMany(entity => entity.GetProperties())
                     .Where(property => property.ClrType == typeof(DateTime) || property.ClrType == typeof(DateTime?)))
            property.SetValueConverter(utc);
    }

}
