using Microsoft.Extensions.Logging;

namespace Nagi.Core.Data;

public sealed class LibraryWriteLock : IDisposable
{
    private readonly SemaphoreSlim _semaphore = new(1, 1);
    private readonly CancellationTokenSource _shutdownCts = new();
    private readonly ILogger<LibraryWriteLock> _logger;
    private CancellationTokenSource? _activeScanCts;
    private int _disposeState;

    public LibraryWriteLock(ILogger<LibraryWriteLock> logger)
    {
        _logger = logger;
    }

    public CancellationToken ShutdownToken => _shutdownCts.Token;

    public Task WaitAsync(CancellationToken cancellationToken) => _semaphore.WaitAsync(cancellationToken);

    public void Release() => _semaphore.Release();

    public void ReplaceActiveScan(CancellationTokenSource cts, string reason) =>
        CancelScan(Interlocked.Exchange(ref _activeScanCts, cts), reason);

    public void ClearActiveScan(CancellationTokenSource cts) => Interlocked.CompareExchange(ref _activeScanCts, null, cts);

    public void CancelActiveScan(string reason) => CancelScan(Volatile.Read(ref _activeScanCts), reason);

    private void CancelScan(CancellationTokenSource? activeScan, string reason)
    {
        if (activeScan is null || activeScan.IsCancellationRequested) return;

        _logger.LogInformation("Cancelling active library scan before {Reason}.", reason);
        try
        {
            activeScan.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposeState, 1) != 0) return;
        // The semaphore has no wait handle, so it stays usable while cancelled operations unwind.
        _shutdownCts.Cancel();
    }
}
