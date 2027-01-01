using System.IO.Pipes;
using System.Text.Json;
using Nagi.Presentation.Shell;
using Serilog;
using System.Text.Json.Serialization;

namespace Nagi.WinUI.Helpers;

internal sealed partial class SingleInstanceManager : IDisposable
{
    private readonly string _mutexName;
    private readonly string _pipeName;
    private Mutex? _mutex;
    private CancellationTokenSource? _pipeServerCts;
    private Task? _pipeServerTask;
    private bool _isDisposed;
    private bool _hasOwnership;

    public SingleInstanceManager(string instanceId = "9A8B7C6D")
    {
        // One instance per sign-in session: each user has their own library, and pipe names are machine-wide.
        using var process = System.Diagnostics.Process.GetCurrentProcess();
        var sessionId = process.SessionId;
        _mutexName = GetMutexName(instanceId);
        _pipeName = $"NagiMusicPlayer-Activation-{instanceId}-{sessionId}";
    }

    internal static string GetMutexName(string instanceId) => $@"Local\NagiMusicPlayer-{instanceId}";

    public bool TryAcquire(TimeSpan timeout = default)
    {
        _mutex = new Mutex(false, _mutexName);
        try
        {
            return _hasOwnership = _mutex.WaitOne(timeout);
        }
        catch (AbandonedMutexException)
        {
            return _hasOwnership = true;
        }
    }

    public async Task<bool> SendActivationAsync(string? filePath, LaunchCommand command, CancellationToken cancellationToken = default)
    {
        try
        {
            await using var pipe = new NamedPipeClientStream(".", _pipeName, PipeDirection.Out);
            await pipe.ConnectAsync(3000, cancellationToken);
            await JsonSerializer.SerializeAsync(pipe, new ActivationMessage { FilePath = filePath, Command = command },
                ActivationJson.Default.ActivationMessage, cancellationToken);
            return true;
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Failed to send activation to the running instance.");
            return false;
        }
    }

    public void StartListening(Action<string?, LaunchCommand> onActivation)
    {
        _pipeServerCts = new CancellationTokenSource();
        var token = _pipeServerCts.Token;
        _pipeServerTask = Task.Run(() => RunPipeServerAsync(onActivation, token));
    }

    private async Task RunPipeServerAsync(Action<string?, LaunchCommand> onActivation, CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                using var pipe = new NamedPipeServerStream(_pipeName, PipeDirection.In,
                    NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
                try
                {
                    await pipe.WaitForConnectionAsync(cancellationToken);
                    var message = await JsonSerializer.DeserializeAsync(pipe, ActivationJson.Default.ActivationMessage,
                        cancellationToken);
                    if (message is not null) onActivation(message.FilePath, message.Command);
                }
                catch (Exception ex) when (ex is IOException or JsonException)
                {
                    Log.Warning(ex, "Failed to read activation message.");
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Activation listener stopped unexpectedly.");
        }
    }

    public void Dispose()
    {
        if (_isDisposed) return;
        _isDisposed = true;
        _pipeServerCts?.Cancel();
        _pipeServerTask?.GetAwaiter().GetResult();
        _pipeServerCts?.Dispose();
        if (_hasOwnership) _mutex!.ReleaseMutex();
        _mutex?.Dispose();
    }

    private sealed class ActivationMessage
    {
        public string? FilePath { get; set; }
        public LaunchCommand Command { get; set; }
    }

    [JsonSerializable(typeof(ActivationMessage))]
    private sealed partial class ActivationJson : JsonSerializerContext;
}
