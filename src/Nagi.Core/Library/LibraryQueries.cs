using Nagi.Core.Model;

namespace Nagi.Core.Library;

internal static class LibraryQueries
{
    public static IQueryable<Song> OnDisk(this IQueryable<Song> songs) => songs.Where(s => s.RemoteId == null);

    public static IQueryable<Folder> OnDisk(this IQueryable<Folder> folders) => folders.Where(f => f.MusicServer == null);
}
