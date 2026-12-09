namespace Nagi.Core.Metadata;

public interface IMetadataService
{
    Task<SongFileMetadata> ExtractMetadataAsync(string filePath, string? baseFolderPath = null,
        bool includeMediaAssets = true, MediaFileFinder? mediaFiles = null);

    Task<string?> GetLyricsPathAsync(string filePath);

    void WriteReplayGain(string filePath, double gainDb, double peak);
}
