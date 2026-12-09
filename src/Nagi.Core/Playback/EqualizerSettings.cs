namespace Nagi.Core.Playback;

public class EqualizerSettings
{
    public const float DefaultPreampDb = 10.0f;

    public const float MaxGainDb = 20.0f;

    public const float MinGainDb = -MaxGainDb;

    public float Preamp { get; set; } = DefaultPreampDb;

    public List<float> BandGains { get; set; } = new();
}
