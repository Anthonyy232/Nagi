namespace Nagi.Core.Playback;

public interface ILoudnessAnalyzer
{
    Task<(double LoudnessLufs, double Peak)?> AnalyzeAsync(string filePath,
        CancellationToken cancellationToken = default);

    Task<bool> IsAvailableAsync();
}
