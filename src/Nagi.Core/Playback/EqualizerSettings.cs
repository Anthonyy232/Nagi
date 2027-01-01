namespace Nagi.Core.Playback;

public class EqualizerSettings
{
    public const float MaxGainDb = 20.0f;

    public const float MinGainDb = -MaxGainDb;

    public float PreampDb { get; set; }

    public List<float> BandGains { get; set; } = new();
}
