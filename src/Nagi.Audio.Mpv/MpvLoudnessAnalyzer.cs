using Nagi.Core.Playback;
using static Nagi.Audio.Mpv.MpvClient;

namespace Nagi.Audio.Mpv;

public sealed class MpvLoudnessAnalyzer : ILoudnessAnalyzer
{
    // ebur128 reports every 100 ms. astats also measures the final partial block.
    private const string Filters = "aformat=sample_rates=48000|44100:channel_layouts=stereo," +
                                   "ebur128=metadata=1,astats=metadata=1:measure_perchannel=none:measure_overall=Peak_level";

    public Task<(double LoudnessLufs, double Peak)?> AnalyzeAsync(string filePath, CancellationToken cancellationToken = default) =>
        Task.Run(() => Analyze(filePath, cancellationToken), cancellationToken);

    private static (double LoudnessLufs, double Peak)? Analyze(string filePath, CancellationToken cancellationToken)
    {
        if (!Path.IsPathFullyQualified(filePath) || filePath.Contains('\0'))
            throw new ArgumentException("Expected a local audio file.", nameof(filePath));

        using var client = new MpvClient();
        client.InitializeAnalysis(Filters);
        using var registration = cancellationToken.Register(client.Wake);
        client.LoadFile(filePath);
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var message = client.Wait();
            if (message.Kind is Event.EndFile or Event.LogMessage or Event.Shutdown or Event.QueueOverflow)
                throw new InvalidDataException($"Could not decode '{filePath}' for loudness analysis.");
            if (message is { Property: Property.Eof, Value: 1 }) break;
        }

        if (client.Measurement("lavfi.r128.I") is not { } loudness || loudness <= -70) return null;
        if (client.Measurement("lavfi.astats.Overall.Peak_level") is not { } peakDb ||
            !double.IsFinite(loudness) || !double.IsFinite(peakDb))
            throw new InvalidDataException($"Invalid loudness measurements for '{filePath}'.");
        return (loudness, Math.Pow(10, peakDb / 20));
    }
}
