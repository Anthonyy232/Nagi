using AwesomeAssertions;
using Nagi.Core.Threading;
using Xunit;

namespace Nagi.Core.Tests.Threading;

public class SemaphoreSlimExtensionsTests
{
    [Fact]
    public void DisposeWhenIdle_DisposesAnIdleSemaphore()
    {
        var semaphore = new SemaphoreSlim(1, 1);

        semaphore.DisposeWhenIdle();

        semaphore.Invoking(s => s.Wait(0)).Should().Throw<ObjectDisposedException>();
    }

    [Fact]
    public async Task DisposeWhenIdle_LeavesAHeldSemaphoreUsableForItsHolderAndWaiters()
    {
        using var semaphore = new SemaphoreSlim(1, 1);
        await semaphore.WaitAsync();
        var waiter = semaphore.WaitAsync();

        semaphore.DisposeWhenIdle();

        semaphore.Release();
        await waiter.WaitAsync(TimeSpan.FromSeconds(5));
        semaphore.Release();
    }

    [Fact]
    public void DisposeWhenIdle_CanBeCalledTwice()
    {
        var semaphore = new SemaphoreSlim(1, 1);
        semaphore.DisposeWhenIdle();

        semaphore.Invoking(s => s.DisposeWhenIdle()).Should().NotThrow();
    }
}
