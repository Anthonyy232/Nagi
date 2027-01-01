namespace Nagi.Core.Playback;

public class EqualizerSettings
{
    public static readonly IReadOnlyList<float> Frequencies =
        [31.25f, 62.5f, 125, 250, 500, 1000, 2000, 4000, 8000, 16000];

    public const float MaxGainDb = 20.0f;
    public const float MinGainDb = -MaxGainDb;

    public float PreampDb { get; set; }

    public List<float> BandGains { get; set; } = Enumerable.Repeat(0f, Frequencies.Count).ToList();
}
