using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Nagi.Core.Platform;
using Nagi.Core.Playback;

namespace Nagi.Core.Settings;

public sealed partial class SettingsService
{
    private const string LibVlcVolumeKey = "AppVolume";
    private readonly ILogger<SettingsService> _logger;
    private readonly IReadOnlyList<Setting> _settings;
    private readonly ISettingsStore _store;

    public SettingsService(ISettingsStore store, IEnumerable<Setting> settings, ILogger<SettingsService> logger)
    {
        _store = store;
        _settings = settings.ToList();
        _logger = logger;
        _store.Values.Remove("LastFmAuthToken");
        UpgradeLibVlcVolume(_store.Values);
    }

    public event Action<Setting>? SettingChanged;

    public T Get<T>(Setting<T> setting)
    {
        try
        {
            return setting.ReadFrom(_store);
        }
        catch (JsonException ex)
        {
            _logger.LogWarning(ex, "Ignoring the malformed saved value of setting {Key}.", setting.Key);
            return setting.Default;
        }
    }

    public void Set<T>(Setting<T> setting, T value)
    {
        var current = ReadStoredValue(setting);
        var stored = setting.Write(value);
        if (Equals(current, stored)) return;

        var previous = StoredFormOf(setting, current);
        if (stored is null) _store.Values.Remove(setting.Key);
        else _store.Values[setting.Key] = stored;
        if (!Equals(previous, stored)) SettingChanged?.Invoke(setting);
    }

    public void ResetToDefaults()
    {
        var previous = _settings.Select(setting =>
            (Setting: setting, Value: StoredFormOf(setting, ReadStoredValue(setting)))).ToList();
        _store.Values.Clear();
        foreach (var (setting, value) in previous)
            if (!Equals(value, setting.StoredFormOf(null))) SettingChanged?.Invoke(setting);

        _logger.LogInformation("All application settings have been reset to their default values.");
    }

    public string Export()
    {
        var snapshot = new Dictionary<string, StoredSetting>();
        foreach (var setting in _settings)
            if (_store.Values.TryGetValue(setting.Key, out var value))
            {
                if (ToJsonElement(value) is { } element)
                    snapshot[setting.Key] = new StoredSetting(value.GetType().Name, element);
                else
                    _logger.LogWarning("Leaving setting {Key} out of the export: {Type} is not a stored setting type.",
                        setting.Key, value.GetType().Name);
            }

        return JsonSerializer.Serialize(snapshot, SettingsJson.Default.DictionaryStringStoredSetting);
    }

    public void Import(string snapshot)
    {
        var values = new Dictionary<string, object>();
        try
        {
            var entries = JsonElement.Parse(snapshot);
            foreach (var key in _settings.Select(setting => setting.Key).Append(LibVlcVolumeKey))
                if (entries.TryGetProperty(key, out var entry))
                    values.Add(key, ToStoredValue(entry.Deserialize(SettingsJson.Default.StoredSetting)));
            UpgradeLibVlcVolume(values);
            if (values.Count == 0 && entries.GetPropertyCount() > 0)
                throw new JsonException("The settings snapshot has no recognized settings.");
        }
        catch (Exception ex) when (ex is InvalidOperationException or FormatException)
        {
            throw new JsonException("The settings snapshot has a value of the wrong type.", ex);
        }

        _store.Values.Clear();
        foreach (var (key, value) in values) _store.Values[key] = value;
        _logger.LogInformation("Imported {Count} settings.", values.Count);
    }

    private static void UpgradeLibVlcVolume(IDictionary<string, object> values)
    {
        if (!values.TryGetValue(LibVlcVolumeKey, out var stored)) return;
        if (stored is double level && double.IsFinite(level))
            values.TryAdd(PlaybackSettings.Volume.Key, Math.Pow(Math.Clamp(level, 0, 1), 3));
        values.Remove(LibVlcVolumeKey);
    }

    private object? ReadStoredValue(Setting setting) =>
        _store.Values.TryGetValue(setting.Key, out var value) ? value : null;

    private static object? StoredFormOf(Setting setting, object? stored)
    {
        try
        {
            return setting.StoredFormOf(stored);
        }
        catch (JsonException)
        {
            return setting.StoredFormOf(null);
        }
    }

    private static object ToStoredValue(StoredSetting? setting) => setting?.Type switch
    {
        null => throw new JsonException("A setting is missing its type."),
        nameof(Boolean) => setting.Value.GetBoolean(),
        nameof(Int32) => setting.Value.GetInt32(),
        nameof(Int64) => setting.Value.GetInt64(),
        nameof(Double) => ReadFiniteDouble(setting.Value),
        nameof(String) => setting.Value.GetString() ?? throw new JsonException("A string setting cannot be null."),
        _ => throw new JsonException($"Unsupported setting type '{setting.Type}'.")
    };

    private static double ReadFiniteDouble(JsonElement value)
    {
        var number = value.GetDouble();
        return double.IsFinite(number) ? number : throw new JsonException("A numeric setting must be finite.");
    }

    private static JsonElement? ToJsonElement(object value) => value switch
    {
        bool flag => JsonSerializer.SerializeToElement(flag, SettingsJson.Default.Boolean),
        int number => JsonSerializer.SerializeToElement(number, SettingsJson.Default.Int32),
        long number => JsonSerializer.SerializeToElement(number, SettingsJson.Default.Int64),
        double number => JsonSerializer.SerializeToElement(number, SettingsJson.Default.Double),
        string text => JsonSerializer.SerializeToElement(text, SettingsJson.Default.String),
        _ => null
    };

    private sealed record StoredSetting(string Type, JsonElement Value);

    [JsonSerializable(typeof(Dictionary<string, StoredSetting>))]
    [JsonSerializable(typeof(bool))]
    [JsonSerializable(typeof(int))]
    [JsonSerializable(typeof(long))]
    [JsonSerializable(typeof(double))]
    [JsonSerializable(typeof(string))]
    private sealed partial class SettingsJson : JsonSerializerContext;
}
