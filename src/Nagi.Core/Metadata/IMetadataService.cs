namespace Nagi.Core.Metadata;

public interface IMetadataService
{
    Task<SongFileMetadata> ExtractMetadataAsync(string filePath, string? baseFolderPath = null,
        bool includeMediaAssets = true, MediaFileFinder? mediaFiles = null);

    Task<string?> GetLyricsPathAsync(string filePath);

    // A stale file invalidates the analysis (null). A failed write still leaves a usable gain, without a new timestamp.
    ReplayGainWrite? WriteReplayGain(string filePath, DateTime? expectedModifiedUtc, double gainDb, double peak);
}

public sealed record ReplayGainWrite(double GainDb, double Peak, DateTime? ModifiedUtc = null,
    IReadOnlyDictionary<string, string>? Tags = null);
