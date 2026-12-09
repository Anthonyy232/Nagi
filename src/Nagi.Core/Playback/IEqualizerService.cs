namespace Nagi.Core.Playback;

public interface IEqualizerService
{
    IReadOnlyList<(uint Index, float Frequency)> Bands { get; }

    EqualizerSettings? CurrentSettings { get; }

    IReadOnlyList<EqualizerPreset> Presets { get; }

    event Action? SettingsChanged;

    Task InitializeAsync();

    Task SetBandGainAsync(uint bandIndex, float gain);

    Task SetBandGainsAsync(IEnumerable<float> gains);

    Task SetPreampAsync(float gain);

    Task ResetAsync();

    EqualizerPreset? GetMatchingPreset(IEnumerable<float> bandGains);
}
