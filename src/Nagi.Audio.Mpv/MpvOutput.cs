using Nagi.Core.Playback;
using Nagi.Core.Settings;

namespace Nagi.Audio.Mpv;

internal readonly struct MpvOutput
{
    private const string WasapiPrefix = "wasapi/";
    private const string RenderDevicePrefix = "{0.0.0.00000000}.";

    private enum Mode { Default, WasapiShared, WasapiExclusive }

    private readonly Mode _mode;

    private MpvOutput(Mode mode) => _mode = mode;

    internal static bool UsesWasapi => OperatingSystem.IsWindows();

    internal static MpvOutput Configure(MpvClient client, SettingsService settings)
    {
        if (!UsesWasapi) return default;

        var exclusive = settings.Get(PlaybackSettings.ExclusiveMode);
        client.Set("audio-exclusive", exclusive ? "yes" : "no");
        return new MpvOutput(exclusive ? Mode.WasapiExclusive : Mode.WasapiShared);
    }

    // In exclusive WASAPI mode, ao-volume and ao-mute control the hardware endpoint.
    internal bool UseSessionMixer => _mode == Mode.WasapiShared;

    // Shared WASAPI already uses the Windows mix rate across sample-rate changes.
    internal string GaplessMode => _mode == Mode.WasapiShared ? "yes" : "weak";

    // WASAPI may still have the final block queued when mpv reports EOF.
    internal TimeSpan DrainDelay => _mode == Mode.Default ? TimeSpan.Zero : TimeSpan.FromMilliseconds(100);

    internal string? DeviceId(string name)
    {
        if (_mode == Mode.Default) return name == "auto" ? null : name;
        if (!name.StartsWith(WasapiPrefix, StringComparison.Ordinal)) return null;

        var endpoint = name[WasapiPrefix.Length..];
        return Guid.TryParse(endpoint, out _) ? RenderDevicePrefix + endpoint : endpoint;
    }

    internal string DeviceName(string id)
    {
        if (id.Length == 0) return "auto";
        return _mode == Mode.Default ? id : WasapiPrefix + id;
    }
}
