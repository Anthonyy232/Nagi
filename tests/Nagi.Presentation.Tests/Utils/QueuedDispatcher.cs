using System.Diagnostics.CodeAnalysis;
using System.Threading.Channels;
using Nagi.Core.Platform;

namespace Nagi.Presentation.Tests.Utils;

/// <summary>Holds dispatched callbacks until the test runs them, so it can interleave a reset or a newer update.</summary>
internal sealed class QueuedDispatcher : IDispatcherService
{
    private readonly Channel<Func<Task>> _queued = Channel.CreateUnbounded<Func<Task>>();

    /// <summary>While false, callbacks run at once, as on the UI thread.</summary>
    public bool Hold { get; set; } = true;

    public bool HasThreadAccess => !Hold;

    public bool TryEnqueue(Action action)
    {
        if (!Hold)
        {
            action();
            return true;
        }
        return _queued.Writer.TryWrite(() =>
        {
            action();
            return Task.CompletedTask;
        });
    }

    public Task EnqueueAsync(Func<Task> function)
    {
        if (!Hold) return function();
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _queued.Writer.TryWrite(async () =>
        {
            try
            {
                await function();
                done.SetResult();
            }
            catch (Exception ex)
            {
                done.SetException(ex);
            }
        });
        return done.Task;
    }

    public Task<T> EnqueueAsync<T>(Func<T> function)
    {
        if (!Hold) return Task.FromResult(function());
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        _queued.Writer.TryWrite(() =>
        {
            try
            {
                done.SetResult(function());
            }
            catch (Exception ex)
            {
                done.SetException(ex);
            }
            return Task.CompletedTask;
        });
        return done.Task;
    }

    public bool TryDequeue([MaybeNullWhen(false)] out Func<Task> callback) => _queued.Reader.TryRead(out callback);

    public Task<Func<Task>> NextAsync() => _queued.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));

    public async Task DrainAsync()
    {
        while (_queued.Reader.TryRead(out var callback)) await callback();
    }
}
