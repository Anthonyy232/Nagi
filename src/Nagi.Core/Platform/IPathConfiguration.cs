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

    IReadOnlyList<string> LibraryCacheFolders { get; }

    string RomanizationPacksPath { get; }

    string DatabasePath { get; }

    string LogsDirectory { get; }
}
