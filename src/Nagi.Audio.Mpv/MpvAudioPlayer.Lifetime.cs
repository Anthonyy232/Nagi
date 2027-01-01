using Microsoft.Extensions.Logging;
using Nagi.Core.Playback;

namespace Nagi.Audio.Mpv;

public sealed partial class MpvAudioPlayer
{
    private readonly Lock _gate = new();
    private readonly Queue<(Action<MpvClient> Execute, Action<Exception> Fail)> _commands = new();
    private Task? _worker;
    private MpvClient? _client;
    private Exception? _failure;
    private volatile bool _disposed;

    internal bool UseNullOutput { get; init; }

    private Task RunAsync(Action<MpvClient> command) => RunAsync(client =>
    {
        command(client);
        return true;
    });

    private Task<T> RunAsync<T>(Func<MpvClient, T> command, T unavailable = default!)
    {
        lock (_gate)
        {
            if (_disposed) return Task.FromResult(unavailable);
            if (_failure != null) return Task.FromException<T>(_failure);
            var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            _commands.Enqueue((client => completion.SetResult(command(client)), completion.SetException));
            _worker ??= Task.Factory.StartNew(Run, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            _client?.Wake();
            return completion.Task;
        }
    }

    private void Run()
    {
        MpvClient? client = null;
        try
        {
            client = new MpvClient();
            if (UseNullOutput) client.Set("ao", "null");
            var version = appInfo.Version;
            _output = MpvOutput.Configure(client, settings);
            client.Initialize(string.IsNullOrWhiteSpace(version) ? "Nagi" : $"Nagi/{version.Trim()}");
            var saved = settings.Get(PlaybackSettings.AudioOutputDeviceId);
            if (saved.Length > 0 && !SelectDevice(client, saved))
                logger.LogWarning("Saved audio output is unavailable. Using the system default.");

            lock (_gate) _client = client;
            while (!_disposed)
            {
                (Action<MpvClient> Execute, Action<Exception> Fail) command;
                lock (_gate) _commands.TryDequeue(out command);
                if (command.Execute != null)
                {
                    try { command.Execute(client); }
                    catch (Exception ex) { command.Fail(ex); }
                }

                var timeout = command.Execute != null ? 0 : NextUpdate();
                HandleEvent(client, client.Wait(timeout));
                UpdateOutput(client);
            }
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "The libmpv playback loop stopped.");
            lock (_gate) _failure = ex;
        }
        finally
        {
            var failedTrack = _failure != null && _track != null;
            _track = null;
            lock (_gate)
            {
                _client = null;
                while (_commands.TryDequeue(out var command))
                    command.Fail(_failure ?? new ObjectDisposedException(nameof(MpvAudioPlayer)));
            }

            client?.Dispose();
            if (failedTrack) Notify(static player => player.ErrorOccurred?.Invoke());
        }
    }

    private void Notify(Action<MpvAudioPlayer> callback, Track? track = null)
    {
        if (_disposed) return;
        dispatcher.TryEnqueue(() =>
        {
            if (!_disposed && (track == null || track == _track)) callback(this);
        });
    }

    public void Dispose() => DisposeAsync().AsTask().GetAwaiter().GetResult();

    public ValueTask DisposeAsync()
    {
        lock (_gate)
        {
            _disposed = true;
            _client?.Wake();
            return new ValueTask(_worker ?? Task.CompletedTask);
        }
    }
}
