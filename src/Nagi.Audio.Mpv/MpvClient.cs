using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Nagi.Core.Playback;

[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.System32)]

namespace Nagi.Audio.Mpv;

internal sealed unsafe partial class MpvClient : SafeHandleZeroOrMinusOneIsInvalid
{
    private const string Library = "libmpv-2.dll";
    private const int PropertyNotFound = -8;
    private const int PropertyUnavailable = -10;
    private const int PropertyError = -11;
    private const int CommandError = -12;

    static MpvClient()
    {
        if (OperatingSystem.IsWindows()) return;

        NativeLibrary.SetDllImportResolver(typeof(MpvClient).Assembly, static (name, assembly, searchPath) =>
        {
            if (name != Library) return 0;
            var file = OperatingSystem.IsMacOS() ? "libmpv.2.dylib" : "libmpv.so.2";
            return NativeLibrary.Load(file, assembly, searchPath);
        });
    }

    internal MpvClient() : base(true)
    {
        var version = ClientApiVersion().Value;
        if (version >> 16 != 2 || (version & 0xffff) < 6)
            throw new NotSupportedException($"Expected libmpv client API 2.6 or later in major version 2, got {version >> 16}.{version & 0xffff}.");
        SetHandle(Create());
        if (IsInvalid) throw new InvalidOperationException("mpv_create failed.");
    }

    internal void Initialize(string userAgent)
    {
        Set("user-agent", userAgent);
        Set("tls-verify", "yes");
        Set("audio-client-name", "Nagi");
        Set("volume-gain-max", EqualizerSettings.MaxGainDb);
        Set("gapless-audio", "no");
        Set("prefetch-playlist", "yes");
        Set("keep-open-pause", "no");
        InitializeAudio();
        ObserveDouble(Property.Position, "time-pos");
        ObserveDouble(Property.Duration, "duration");
        ObserveDouble(Property.AudioPts, "audio-pts");
        Check(Observe(this, Property.Devices, "audio-device-list", Format.None), "audio-device-list");
    }

    internal void InitializeAnalysis(string filters)
    {
        Set("ao", "null");
        Set("ao-null-untimed", "yes");
        Set("keep-open", "yes");
        Set("af", $"@measure:lavfi=[{filters}]:o=[threads=1]");
        Check(RequestLogMessages(this, "error"), "request log messages");
        InitializeAudio();
    }

    private void InitializeAudio()
    {
        Set("vid", "no");
        Set("sid", "no");
        Set("autoload-files", "no");
        Set("access-references", "no");
        DisableScriptOption("load-scripts");
        DisableScriptOption("ytdl");
        Set("input-media-keys", "no");
        Check(InitializeNative(this), "initialize");
        Check(Observe(this, Property.Eof, "eof-reached", Format.Flag), "eof-reached");
    }

    private void DisableScriptOption(string name)
    {
        // Builds without scripting omit these properties entirely.
        var status = SetProperty(this, name, "no");
        if (status != PropertyNotFound) Check(status, name);
    }

    internal double? Measurement(string key)
    {
        Node value;
        var status = GetProperty(this, $"af-metadata/measure/by-key/{key}", Format.Node, &value);
        if (status == PropertyNotFound) return null;
        Check(status, key);
        try { return double.Parse(value.Text, CultureInfo.InvariantCulture); }
        finally { FreeNode(&value); }
    }

    private void ObserveDouble(Property id, string name) => Check(Observe(this, id, name, Format.Double), name);

    internal void Set(string name, string value) => Check(SetProperty(this, name, value), name);

    internal void Set(string name, double value) => Set(name, value.ToString(CultureInfo.InvariantCulture));

    internal bool ClearOtherEntries(long expected)
    {
        Command("playlist-clear");
        long retained;
        return GetProperty(this, "playlist/0/id", Format.Int64, &retained) >= 0 && retained == expected;
    }

    internal double GetDuration()
    {
        double value;
        var status = GetProperty(this, "duration", Format.Double, &value);
        if (status == PropertyUnavailable) return 0;
        Check(status, "duration");
        return value;
    }

    internal double? GetSessionVolume()
    {
        double value;
        return HasMixerProperty(GetProperty(this, "ao-volume", Format.Double, &value), "ao-volume") ? value : null;
    }

    internal bool? GetSessionMute()
    {
        int flag;
        return HasMixerProperty(GetProperty(this, "ao-mute", Format.Flag, &flag), "ao-mute") ? flag != 0 : null;
    }

    internal bool TrySetSession(string name, string value) => HasMixerProperty(SetProperty(this, name, value), name);

    private static bool HasMixerProperty(int status, string name)
    {
        // Closing the audio output reports PROPERTY_ERROR before END_FILE reaches the client.
        if (status is PropertyUnavailable or PropertyError) return false;
        Check(status, name);
        return true;
    }

    internal IReadOnlyList<AudioOutputDeviceInfo> Devices(MpvOutput output)
    {
        Node list;
        Check(GetProperty(this, "audio-device-list", Format.Node, &list), "audio-device-list");
        try
        {
            var devices = new List<AudioOutputDeviceInfo>();
            foreach (var item in list.Array)
            {
                var id = output.DeviceId(item.Field("name").Text);
                if (id != null) devices.Add(new AudioOutputDeviceInfo(id, item.Field("description").Text));
            }

            return devices;
        }
        finally
        {
            FreeNode(&list);
        }
    }

    internal bool TrySetFilterGain(string filter, string target, float gain)
    {
        var status = CommandRet(this,
            ["af-command", filter, "gain", gain.ToString(CultureInfo.InvariantCulture), target, null],
            null);
        if (status == CommandError) return false;
        Check(status, "af-command");
        return true;
    }

    internal void Command(params string[] args)
    {
        Check(CommandRet(this, [.. args, null], null), args[0]);
    }

    internal long LoadFile(string source, string mode = "replace", string? options = null)
    {
        string?[] args = options == null
            ? ["loadfile", source, mode, null]
            : ["loadfile", source, mode, "-1", options, null];
        Node result;
        Check(CommandRet(this, args, &result), "loadfile");
        try
        {
            var entry = result.Field("playlist_entry_id");
            return entry.Format == Format.Int64 ? entry.Integer : throw new InvalidDataException("Missing mpv playlist entry ID.");
        }
        finally
        {
            FreeNode(&result);
        }
    }

    internal void Wake() => Wakeup(this);

    internal Notification Wait(double seconds = -1)
    {
        // All pointers borrowed from mpv_wait_event expire on the next wait.
        var message = WaitEvent(this, seconds);
        switch (message->Kind)
        {
            case Event.StartFile:
                return new(message->Kind, *(long*)message->Data);
            case Event.EndFile:
                var end = (EndFile*)message->Data;
                return new(message->Kind, end->EntryId, end->Reason, end->Error);
            case Event.PropertyChange:
                if (message->Property == Property.Devices) return new(message->Kind, Property: Property.Devices);
                var property = (EventProperty*)message->Data;
                if (property->Format == Format.Flag)
                    return new(message->Kind, Property: message->Property, Value: *(int*)property->Data);
                if (property->Format == Format.Double)
                    return new(message->Kind, Property: message->Property, Value: *(double*)property->Data);
                return default;
            default:
                return new(message->Kind);
        }
    }

    protected override bool ReleaseHandle()
    {
        TerminateDestroy(handle);
        return true;
    }

    private static void Check(int status, string operation)
    {
        if (status < 0)
            throw new InvalidOperationException($"mpv {operation} failed: {Marshal.PtrToStringUTF8(ErrorString(status))} ({status}).");
    }

    internal readonly record struct Notification(Event Kind, long EntryId = 0, EndReason Reason = default,
        int Error = 0, Property Property = default, double Value = 0);

    internal enum Event
    {
        None = 0, Shutdown = 1, LogMessage = 2, StartFile = 6, EndFile = 7, FileLoaded = 8, AudioReconfig = 18,
        Seek = 20, PlaybackRestart = 21, PropertyChange = 22, QueueOverflow = 24
    }

    internal enum EndReason { Eof = 0, Stop = 2, Quit = 3, Error = 4, Redirect = 5 }
    internal enum Property : ulong { Position = 1, Duration = 2, AudioPts = 3, Eof = 4, Devices = 5 }
    private enum Format { None = 0, String = 1, Flag = 3, Int64 = 4, Double = 5, Node = 6, Array = 7, Map = 8 }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeEvent
    {
        internal Event Kind;
        internal int Error;
        internal Property Property;
        internal void* Data;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct EventProperty
    {
        internal nint Name;
        internal Format Format;
        internal void* Data;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct EndFile
    {
        internal EndReason Reason;
        internal int Error;
        internal long EntryId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NodeList
    {
        internal int Count;
        internal Node* Values;
        internal nint* Keys;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct Node
    {
        [FieldOffset(0)] internal long Integer;
        [FieldOffset(0)] private nint _text;
        [FieldOffset(0)] private NodeList* _list;
        [FieldOffset(8)] internal Format Format;

        internal readonly string Text => Format == Format.String
            ? Marshal.PtrToStringUTF8(_text)!
            : throw new InvalidDataException("Expected an mpv string.");

        internal readonly ReadOnlySpan<Node> Array => Format == Format.Array
            ? new(_list->Values, _list->Count)
            : throw new InvalidDataException("Expected an mpv array.");

        internal readonly Node Field(string name)
        {
            if (Format == Format.Map)
                for (var i = 0; i < _list->Count; i++)
                    if (Marshal.PtrToStringUTF8(_list->Keys[i]) == name)
                        return _list->Values[i];

            throw new InvalidDataException($"Missing mpv field {name}.");
        }
    }

    [LibraryImport(Library, EntryPoint = "mpv_client_api_version")]
    private static partial CULong ClientApiVersion();

    [LibraryImport(Library, EntryPoint = "mpv_create")]
    private static partial nint Create();

    [LibraryImport(Library, EntryPoint = "mpv_initialize")]
    private static partial int InitializeNative(MpvClient client);

    [LibraryImport(Library, EntryPoint = "mpv_request_log_messages", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int RequestLogMessages(MpvClient client, string level);

    [LibraryImport(Library, EntryPoint = "mpv_terminate_destroy")]
    private static partial void TerminateDestroy(nint handle);

    [LibraryImport(Library, EntryPoint = "mpv_error_string")]
    private static partial nint ErrorString(int error);

    [LibraryImport(Library, EntryPoint = "mpv_command_ret", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int CommandRet(MpvClient client, [In] string?[] args, Node* result);

    [LibraryImport(Library, EntryPoint = "mpv_set_property_string", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int SetProperty(MpvClient client, string name, string value);

    [LibraryImport(Library, EntryPoint = "mpv_get_property", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int GetProperty(MpvClient client, string name, Format format, void* value);

    [LibraryImport(Library, EntryPoint = "mpv_observe_property", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int Observe(MpvClient client, Property id, string name, Format format);

    [LibraryImport(Library, EntryPoint = "mpv_free_node_contents")]
    private static partial void FreeNode(Node* node);

    [LibraryImport(Library, EntryPoint = "mpv_wait_event")]
    private static partial NativeEvent* WaitEvent(MpvClient client, double seconds);

    [LibraryImport(Library, EntryPoint = "mpv_wakeup")]
    private static partial void Wakeup(MpvClient client);
}
