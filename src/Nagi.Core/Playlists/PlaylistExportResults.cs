namespace Nagi.Core.Playlists;

internal record PlaylistImportResult(bool Success, int MatchedSongs, int UnmatchedSongs);

public readonly record struct PlaylistExportSong(string FilePath, string Title, string ArtistName, long DurationTicks);

public record BatchExportResult(bool Success, int PlaylistsExported, int TotalSongs, string? ErrorMessage = null);

public record BatchImportResult(
    int PlaylistsImported,
    int TotalMatchedSongs,
    int TotalUnmatchedSongs,
    int FailedFileCount);
