using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Nagi.Core.Data;
using Nagi.Core.Library;
using Nagi.Core.Metadata;
using Nagi.Core.Threading;

namespace Nagi.Core.Playback;

public class ReplayGainService : IReplayGainService, IDisposable
{
    private const double ReplayGainReference = -18.0;
    private readonly IDbContextFactory<MusicDbContext> _contextFactory;
    private readonly ILogger<ReplayGainService> _logger;
    private readonly ILoudnessAnalyzer _loudnessAnalyzer;
    private readonly IMetadataService _metadataService;
    private readonly SemaphoreSlim _dbLock = new(1, 1);
    private readonly Lock _passLock = new();
    private bool _isPassRunning;
    private bool _isAnotherRoundRequested;

    public ReplayGainService(
        IDbContextFactory<MusicDbContext> contextFactory,
        ILoudnessAnalyzer loudnessAnalyzer,
        IMetadataService metadataService,
        ILogger<ReplayGainService> logger)
    {
        _contextFactory = contextFactory;
        _loudnessAnalyzer = loudnessAnalyzer;
        _metadataService = metadataService;
        _logger = logger;
    }

    private async Task<(double GainDb, double Peak)?> CalculateAsync(string filePath, CancellationToken cancellationToken)
    {
        try
        {
            var result = await _loudnessAnalyzer.AnalyzeAsync(filePath, cancellationToken).ConfigureAwait(false);
            if (result is null) return null;
            var (integratedLoudness, peak) = result.Value;
            var gainDb = ReplayGainReference - integratedLoudness;

            _logger.LogDebug("Calculated ReplayGain for {FilePath}: LUFS={Lufs:F2}, Gain={Gain:F2} dB, Peak={Peak:F6}",
                filePath, integratedLoudness, gainDb, peak);

            return (gainDb, peak);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Error calculating ReplayGain for: {FilePath}", filePath);
            return null;
        }
    }

    public async Task ScanLibraryAsync(IProgress<ScanProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        lock (_passLock)
        {
            if (_isPassRunning)
            {
                _logger.LogDebug("ReplayGain scan already running. Queuing one more round.");
                _isAnotherRoundRequested = true;
                return;
            }

            _isPassRunning = true;
        }

        try
        {
            do await ScanSongsWithoutReplayGainAsync(progress, cancellationToken).ConfigureAwait(false);
            while (TakeAnotherRoundRequest());
        }
        catch
        {
            lock (_passLock) _isPassRunning = _isAnotherRoundRequested = false;
            throw;
        }
    }

    private bool TakeAnotherRoundRequest()
    {
        lock (_passLock)
        {
            if (_isAnotherRoundRequested)
            {
                _isAnotherRoundRequested = false;
                return true;
            }

            _isPassRunning = false;
            return false;
        }
    }

    private async Task ScanSongsWithoutReplayGainAsync(IProgress<ScanProgress>? progress, CancellationToken cancellationToken)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var songsWithoutReplayGain = await context.Songs.OnDisk()
            .Where(s => s.ReplayGainTrackGain == null)
            .Select(s => s.Id)
            .ToListAsync(cancellationToken).ConfigureAwait(false);

        var totalCount = songsWithoutReplayGain.Count;

        if (totalCount == 0)
        {
            _logger.LogInformation("All songs already have ReplayGain data.");
            progress?.Report(new ScanProgress { StatusText = Resources.Strings.ReplayGain_AllSongsScanned, Percentage = 100 });
            return;
        }

        _logger.LogInformation("Found {Count} songs without ReplayGain data.", totalCount);
        progress?.Report(new ScanProgress { StatusText = string.Format(Resources.Strings.ReplayGain_CalculatingCount, totalCount), IsIndeterminate = true });

        const int BatchSize = 50;
        var parallelOptions = new ParallelOptions
        {
            MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2),
            CancellationToken = cancellationToken
        };

        var processed = 0;

        var songGroups = songsWithoutReplayGain.Chunk(BatchSize);

        await Parallel.ForEachAsync(songGroups, parallelOptions, async (batch, ct) =>
        {
            await using var workerContext = await _contextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
            var songs = await workerContext.Songs.Where(song => batch.Contains(song.Id)).ToListAsync(ct).ConfigureAwait(false);
            foreach (var song in songs)
            {
                var result = await CalculateAsync(song.FilePath, ct).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                if (result is { } values)
                {
                    _metadataService.WriteReplayGain(song.FilePath, values.GainDb, values.Peak);
                    song.ReplayGainTrackGain = values.GainDb;
                    song.ReplayGainTrackPeak = values.Peak;
                }

                var currentProcessed = Interlocked.Increment(ref processed);
                progress?.Report(new ScanProgress
                {
                    StatusText = string.Format(Resources.Strings.ReplayGain_CalculatingProgress, currentProcessed, totalCount),
                    Percentage = (double)currentProcessed / totalCount * 100
                });
            }

            await _dbLock.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                await workerContext.SaveChangesAsync(ct).ConfigureAwait(false);
            }
            finally
            {
                _dbLock.Release();
            }
        }).ConfigureAwait(false);

        progress?.Report(new ScanProgress { StatusText = string.Format(Resources.Strings.ReplayGain_Complete, processed), Percentage = 100 });
        _logger.LogInformation("ReplayGain scan complete. Processed {Count} songs.", processed);
    }

    public void Dispose() => _dbLock.DisposeWhenIdle();
}
