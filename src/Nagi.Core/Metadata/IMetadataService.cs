namespace Nagi.Core.Metadata;

public interface IMetadataService
{
    /// <param name="baseFolderPath">Cover art files up to this folder win over embedded art.</param>
    /// <param name="mediaFiles">Shared across a scan, so each directory is listed once.</param>
    /// <returns>Cleaned up even when the file couldn't be read; see <see cref="SongFileMetadata.Failure" />.</returns>
    Task<SongFileMetadata> ExtractMetadataAsync(string filePath, string? baseFolderPath = null,
        bool includeMediaAssets = true, MediaFileFinder? mediaFiles = null);

    /// <summary>Without processing cover art.</summary>
    Task<string?> GetLyricsPathAsync(string filePath);

    /// <summary>Logs rather than throws when the file can't be written.</summary>
    void WriteReplayGain(string filePath, double gainDb, double peak);
}
