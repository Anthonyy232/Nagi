namespace Nagi.Core.Playlists;

public interface IPlaylistExportService
{
    Task<BatchExportResult> ExportAllPlaylistsAsync(string directoryPath);

    Task<BatchImportResult> ImportMultiplePlaylistsAsync(IEnumerable<string> filePaths);
}
