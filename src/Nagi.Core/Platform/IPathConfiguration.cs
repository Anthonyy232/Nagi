namespace Nagi.Core.Platform;

public interface IPathConfiguration
{
    string AppDataRoot { get; }

    string PlaybackStateFilePath { get; }

    string PlaybackPositionFilePath { get; }

    string AlbumArtCachePath { get; }

    string ArtistImageCachePath { get; }

    string PlaylistImageCachePath { get; }

    string LrcCachePath { get; }

    string RomanizationPacksPath { get; }

    string DatabasePath { get; }

    string LogsDirectory { get; }
}

internal static class ProfilePaths
{
    internal static string[] LibraryDirectories(this IPathConfiguration paths) =>
        [paths.AlbumArtCachePath, paths.ArtistImageCachePath, paths.PlaylistImageCachePath, paths.LrcCachePath];

    internal static string[] PlaybackFiles(this IPathConfiguration paths) =>
        [paths.PlaybackStateFilePath, paths.PlaybackPositionFilePath];

    internal static string[] DatabaseSidecars(string databasePath) =>
        [databasePath + "-wal", databasePath + "-shm", databasePath + "-journal"];
}
