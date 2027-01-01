using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Nagi.Core.Model;

namespace Nagi.Core.Data.Interceptors;

public class DenormalizationInterceptor : SaveChangesInterceptor
{
    public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
    {
        SyncEntities(eventData.Context);
        return base.SavingChanges(eventData, result);
    }

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        SyncEntities(eventData.Context);
        return base.SavingChangesAsync(eventData, result, cancellationToken);
    }

    private static void SyncEntities(DbContext? context)
    {
        if (context == null) return;

        var tracker = context.ChangeTracker;
        var detectChanges = tracker.AutoDetectChangesEnabled;
        if (detectChanges) tracker.DetectChanges();
        tracker.AutoDetectChangesEnabled = false;
        try
        {
            SyncFields(context);
        }
        finally
        {
            tracker.AutoDetectChangesEnabled = detectChanges;
        }
    }

    private static void SyncFields(DbContext context)
    {
        var songs = context.ChangeTracker.Entries<Song>().ToDictionary(e => e.Entity.Id);
        foreach (var entry in songs.Values)
        {
            if (entry.State == EntityState.Modified &&
                (entry.Property(s => s.Title).IsModified || entry.Property(s => s.TaggedSortTitle).IsModified))
                entry.Property(s => s.SortTitle).CurrentValue = entry.Entity.TaggedSortTitle ?? SortKeyHelper.Normalize(entry.Entity.Title);
        }

        var albums = context.ChangeTracker.Entries<Album>().ToDictionary(e => e.Entity.Id);
        foreach (var entry in albums.Values)
        {
            if (entry.State == EntityState.Modified &&
                (entry.Property(a => a.Title).IsModified || entry.Property(a => a.TaggedSortTitle).IsModified))
                entry.Property(a => a.SortTitle).CurrentValue = entry.Entity.TaggedSortTitle ?? SortKeyHelper.Normalize(entry.Entity.Title);
        }

        var existingSongs = context.ChangeTracker.Entries<SongArtist>()
            .Where(e => e.State is EntityState.Added or EntityState.Modified or EntityState.Deleted)
            .Select(e => songs.GetValueOrDefault(e.Entity.SongId))
            .OfType<EntityEntry<Song>>().Where(e => e.State != EntityState.Added).Distinct().ToList();
        if (existingSongs.Count > 0)
        {
            var ids = existingSongs.Select(e => e.Entity.Id).ToArray();
            context.Set<SongArtist>().Include(sa => sa.Artist).Where(sa => ids.Contains(sa.SongId)).Load();
        }

        var existingAlbums = context.ChangeTracker.Entries<AlbumArtist>()
            .Where(e => e.State is EntityState.Added or EntityState.Modified or EntityState.Deleted)
            .Select(e => albums.GetValueOrDefault(e.Entity.AlbumId))
            .OfType<EntityEntry<Album>>().Where(e => e.State != EntityState.Added).Distinct().ToList();
        if (existingAlbums.Count > 0)
        {
            var ids = existingAlbums.Select(e => e.Entity.Id).ToArray();
            context.Set<AlbumArtist>().Include(aa => aa.Artist).Where(aa => ids.Contains(aa.AlbumId)).Load();
        }

        foreach (var entry in songs.Values.Where(e => e.State == EntityState.Added)) entry.Entity.SyncDenormalizedFields();
        foreach (var entry in albums.Values.Where(e => e.State == EntityState.Added)) entry.Entity.SyncDenormalizedFields();

        foreach (var entry in existingSongs)
        {
            entry.Entity.SyncDenormalizedFields();
            entry.DetectChanges();
        }

        foreach (var entry in existingAlbums)
        {
            entry.Entity.SyncDenormalizedFields();
            entry.DetectChanges();
        }

        foreach (var entry in context.ChangeTracker.Entries<Artist>()
                     .Where(e => e.State is EntityState.Added or EntityState.Modified))
        {
            if (entry.State == EntityState.Modified && !entry.Property(a => a.Name).IsModified)
                continue;

            entry.Property(a => a.SortName).CurrentValue = SortKeyHelper.Normalize(entry.Entity.Name);
        }
    }
}
