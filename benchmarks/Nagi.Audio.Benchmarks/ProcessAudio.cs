using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Media.Audio;
using Windows.Win32.System.Com.StructuredStorage;
using Windows.Win32.System.Variant;

namespace Nagi.Audio.Benchmarks;

internal sealed class ProcessAudio : IDisposable
{
    internal const int SampleRate = 48000;

    private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Task _reader;
    private volatile bool _stop;
    private readonly List<float> _samples = new(SampleRate * 10);
    private readonly List<(int Start, double TimeMs)> _packets = [];

    internal double TimeMs(int index)
    {
        var packet = _packets.Last(p => p.Start <= index);
        return packet.TimeMs + (index - packet.Start) * 1000d / SampleRate;
    }

    internal int IndexAt(double timeMs)
    {
        var next = _packets.FindIndex(p => p.TimeMs > timeMs);
        if (next == 0) return 0;
        var packet = _packets[(next < 0 ? _packets.Count : next) - 1];
        var index = packet.Start + (int)Math.Ceiling((timeMs - packet.TimeMs) * SampleRate / 1000);
        return Math.Min(index, next < 0 ? _samples.Count : _packets[next].Start);
    }

    internal double LongestGapMs(int center, float threshold)
    {
        // A device restart can leave a hole in the timestamps without delivering silent frames.
        var last = double.NaN;
        var gap = 0d;
        for (var p = 0; p < _packets.Count; p++)
        {
            var (start, time) = _packets[p];
            var end = p + 1 < _packets.Count ? _packets[p + 1].Start : _samples.Count;
            for (var i = Math.Max(start, center - SampleRate); i < Math.Min(end, center + SampleRate); i++)
            {
                if (Math.Abs(_samples[i]) <= threshold) continue;
                var now = time + (i - start) * 1000d / SampleRate;
                if (!double.IsNaN(last)) gap = Math.Max(gap, now - last - 1000d / SampleRate);
                last = now;
            }
        }

        return gap;
    }

    internal ProcessAudio()
    {
        _reader = Task.Factory.StartNew(Read, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        try
        {
            var started = Task.WhenAny(_ready.Task, _reader).WaitAsync(TimeSpan.FromSeconds(6)).GetAwaiter().GetResult();
            started.GetAwaiter().GetResult();
        }
        catch
        {
            _stop = true;
            throw;
        }
    }

    private sealed class Activation : IActivateAudioInterfaceCompletionHandler
    {
        internal readonly TaskCompletionSource<IAudioClient> Client = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public unsafe void ActivateCompleted(IActivateAudioInterfaceAsyncOperation activateOperation)
        {
            try
            {
                HRESULT result;
                activateOperation.GetActivateResult(&result, out var instance);
                result.ThrowOnFailure();
                Client.SetResult((IAudioClient)instance);
            }
            catch (Exception ex)
            {
                Client.SetException(ex);
            }
        }
    }

    private static unsafe IAudioClient Activate()
    {
        var parameters = new AUDIOCLIENT_ACTIVATION_PARAMS
        {
            ActivationType = AUDIOCLIENT_ACTIVATION_TYPE.AUDIOCLIENT_ACTIVATION_TYPE_PROCESS_LOOPBACK
        };
        parameters.ProcessLoopbackParams.TargetProcessId = (uint)Environment.ProcessId;
        parameters.ProcessLoopbackParams.ProcessLoopbackMode = PROCESS_LOOPBACK_MODE.PROCESS_LOOPBACK_MODE_INCLUDE_TARGET_PROCESS_TREE;
        var value = new PROPVARIANT();
        value.vt = VARENUM.VT_BLOB;
        value.blob.cbSize = (uint)sizeof(AUDIOCLIENT_ACTIVATION_PARAMS);
        value.blob.pBlobData = (byte*)&parameters;

        var activation = new Activation();
        PInvoke.ActivateAudioInterfaceAsync(PInvoke.VIRTUAL_AUDIO_DEVICE_PROCESS_LOOPBACK, typeof(IAudioClient).GUID,
            value, activation, out var operation).ThrowOnFailure();
        var client = activation.Client.Task.WaitAsync(TimeSpan.FromSeconds(4)).GetAwaiter().GetResult();
        GC.KeepAlive(operation);
        return client;
    }

    private unsafe void Read()
    {
        var audio = Activate();
        var format = new WAVEFORMATEX
        {
            wFormatTag = (ushort)PInvoke.WAVE_FORMAT_IEEE_FLOAT,
            nSamplesPerSec = SampleRate,
            wBitsPerSample = 32,
            nChannels = 2,
            nBlockAlign = 8,
            nAvgBytesPerSec = SampleRate * 8
        };
        using var available = new AutoResetEvent(false);
        audio.Initialize(AUDCLNT_SHAREMODE.AUDCLNT_SHAREMODE_SHARED,
            PInvoke.AUDCLNT_STREAMFLAGS_LOOPBACK | PInvoke.AUDCLNT_STREAMFLAGS_EVENTCALLBACK,
            TimeSpan.TicksPerSecond, 0, &format, null);
        audio.SetEventHandle((HANDLE)available.SafeWaitHandle.DangerousGetHandle());
        var captureId = typeof(IAudioCaptureClient).GUID;
        audio.GetService(&captureId, out var service);
        var capture = (IAudioCaptureClient)Marshal.GetObjectForIUnknown((nint)service);
        Marshal.Release((nint)service);
        audio.Start();
        try
        {
            while (!_stop)
            {
                capture.GetNextPacketSize(out var count);
                if (count == 0)
                {
                    if (!available.WaitOne(1000)) throw new TimeoutException("No process loopback packets.");
                    continue;
                }

                byte* data;
                ulong timestamp;
                capture.GetBuffer(&data, out var frames, out var flags, null, &timestamp);
                try
                {
                    if ((flags & (uint)_AUDCLNT_BUFFERFLAGS.AUDCLNT_BUFFERFLAGS_TIMESTAMP_ERROR) != 0)
                        throw new InvalidDataException("Unreliable loopback packet timestamp.");
                    if (_samples.Count == 0) _ready.SetResult();
                    _packets.Add((_samples.Count, timestamp / 10000d));

                    var silent = (flags & (uint)_AUDCLNT_BUFFERFLAGS.AUDCLNT_BUFFERFLAGS_SILENT) != 0;
                    for (var i = 0; i < frames; i++) _samples.Add(silent ? 0 : ((float*)data)[2 * i]);
                }
                finally
                {
                    capture.ReleaseBuffer(frames);
                }
            }
        }
        finally
        {
            audio.Stop();
            Marshal.ReleaseComObject(capture);
            Marshal.ReleaseComObject(audio);
        }
    }

    internal List<float> Finish()
    {
        _stop = true;
        _reader.GetAwaiter().GetResult();
        return _samples;
    }

    public void Dispose()
    {
        if (!_stop) Finish();
    }
}
