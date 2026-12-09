namespace Nagi.Core.Platform;

public interface IDispatcherService
{
    bool HasThreadAccess { get; }

    bool TryEnqueue(Action action);

    Task EnqueueAsync(Func<Task> function);

    Task<T> EnqueueAsync<T>(Func<T> function);
}
