using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Nagi.Core.Data;
using Nagi.Core.Library;
using Nagi.Core.Metadata;

namespace Nagi.Core.Playback;

public class ReplayGainService : IReplayGainService
{
    private const double ReplayGainReference = -18.0;
    private readonly IDbContextFactory<MusicDbContext> _contextFactory;
    private readonly ILogger<ReplayGainService> _logger;
    private readonly ILoudnessAnalyzer _loudnessAnalyzer;
    private readonly IMetadataService _metadataService;
    private readonly LibraryNotifier _notifier;
    private readonly Lock _passLock = new();
    private bool _isPassRunning;
    private bool _isAnotherRoundRequested;

    public ReplayGainService(
        IDbContextFactory<MusicDbContext> contextFactory,
        ILoudnessAnalyzer loudnessAnalyzer,
        IMetadataService metadataService,
        LibraryNotifier notifier,
        ILogger<ReplayGainService> logger)
    {
        _contextFactory = contextFactory;
        _loudnessAnalyzer = loudnessAnalyzer;
        _metadataService = metadataService;
        _notifier = notifier;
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
        using var slots = new SemaphoreSlim(Math.Clamp(Environment.ProcessorCount / 2, 1, 8));
        var processed = 0;
        var changed = false;
        try
        {
            foreach (var batch in songsWithoutReplayGain.Chunk(BatchSize))
            {
                var songs = await context.Songs.OnDisk()
                    .Where(song => batch.Contains(song.Id) && song.ReplayGainTrackGain == null)
                    .Select(song => new ScanTarget(song.Id, song.FilePath, song.FileModifiedDate))
                    .ToListAsync(cancellationToken).ConfigureAwait(false);
                try
                {
                    await Task.WhenAll(songs.Select(ScanSongAsync)).ConfigureAwait(false);
                }
                finally
                {
                    // Completed tag writes survive cancellation, so commit their matching database updates.
                    changed |= await SaveCompletedAsync(context, songs).ConfigureAwait(false);
                }
                cancellationToken.ThrowIfCancellationRequested();
            }
        }
        finally
        {
            if (changed) _notifier.Raise(LibraryChangeKind.SongsChanged);
        }

        progress?.Report(new ScanProgress { StatusText = string.Format(Resources.Strings.ReplayGain_Complete, processed), Percentage = 100 });
        _logger.LogInformation("ReplayGain scan complete. Processed {Count} songs.", processed);

        async Task ScanSongAsync(ScanTarget song)
        {
            await slots.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                var result = await CalculateAsync(song.FilePath, cancellationToken).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                if (result is { } values)
                    song.Result = _metadataService.WriteReplayGain(song.FilePath, song.ModifiedUtc, values.GainDb, values.Peak);

                var current = Interlocked.Increment(ref processed);
                progress?.Report(new ScanProgress
                {
                    StatusText = string.Format(Resources.Strings.ReplayGain_CalculatingProgress, current, totalCount),
                    Percentage = (double)current / totalCount * 100
                });
            }
            finally
            {
                slots.Release();
            }
        }
    }

    private sealed record ScanTarget(Guid Id, string FilePath, DateTime? ModifiedUtc)
    {
        public ReplayGainWrite? Result { get; set; }
    }

    private static async Task<bool> SaveCompletedAsync(MusicDbContext context, List<ScanTarget> songs)
    {
        if (songs.All(song => song.Result is null)) return false;

        await using var transaction = await context.Database.BeginTransactionAsync().ConfigureAwait(false);
        var changed = 0;
        foreach (var song in songs)
        {
            if (song.Result is not { } result) continue;
            var tags = result.Tags is null ? null : SongTags.Serialize(result.Tags);
            changed += await context.Songs
                .Where(s => s.Id == song.Id && s.FilePath == song.FilePath && s.FileModifiedDate == song.ModifiedUtc &&
                            s.ReplayGainTrackGain == null)
                .ExecuteUpdateAsync(setters =>
                {
                    setters.SetProperty(s => s.ReplayGainTrackGain, result.GainDb)
                        .SetProperty(s => s.ReplayGainTrackPeak, result.Peak);
                    if (result.ModifiedUtc.HasValue)
                        setters.SetProperty(s => s.FileModifiedDate, result.ModifiedUtc)
                            .SetProperty(s => s.Tags, tags);
                }).ConfigureAwait(false);
        }
        await transaction.CommitAsync().ConfigureAwait(false);
        return changed > 0;
    }
}
