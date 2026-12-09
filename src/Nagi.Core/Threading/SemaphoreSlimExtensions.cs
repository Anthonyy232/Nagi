namespace Nagi.Core.Threading;

public static class SemaphoreSlimExtensions
{
    public static void DisposeWhenIdle(this SemaphoreSlim semaphore)
    {
        try
        {
            if (semaphore.Wait(0)) semaphore.Dispose();
        }
        catch (ObjectDisposedException)
        {
        }
    }
}
