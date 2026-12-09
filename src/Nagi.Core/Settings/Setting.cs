using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Nagi.Core.Platform;

namespace Nagi.Core.Settings;

public abstract class Setting
{
    private protected Setting(string key) => Key = key;

    public string Key { get; }

    internal abstract object? StoredFormOf(object? stored);

    public static Setting<T> Value<T>(string key, T defaultValue, Func<T, T>? normalize = null) =>
        new(key, () => defaultValue, stored => stored is T value ? value : defaultValue, value => value, normalize);

    public static Setting<T> EnumName<T>(string key, T defaultValue) where T : struct, Enum =>
        new(key, () => defaultValue,
            stored => stored is string name && Enum.TryParse(name, out T value) && Enum.IsDefined(value)
                ? value
                : defaultValue,
            value => value.ToString());

    public static Setting<T> Json<T>(string key, JsonTypeInfo<T> typeInfo, Func<T> defaultValue,
        Func<T, T>? normalize = null) where T : class =>
        new(key, defaultValue,
            stored => stored is string json ? JsonSerializer.Deserialize(json, typeInfo) ?? defaultValue() : defaultValue(),
            value => value is null ? null : JsonSerializer.Serialize(value, typeInfo), normalize);

    public static Setting<T?> OptionalJson<T>(string key, JsonTypeInfo<T> typeInfo) where T : class =>
        new(key, () => null,
            stored => stored is string json ? JsonSerializer.Deserialize(json, typeInfo) : null,
            value => value is null ? null : JsonSerializer.Serialize(value, typeInfo));

    public static IEnumerable<Setting> DeclaredIn(
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicFields)] Type type) =>
        type.GetFields(BindingFlags.Public | BindingFlags.Static).Select(field => field.GetValue(null)).OfType<Setting>();
}

public sealed class Setting<T> : Setting
{
    private readonly Func<T> _defaultValue;
    private readonly Func<T, T> _normalize;
    private readonly Func<object, T> _read;
    private readonly Func<T, object?> _write;

    public Setting(string key, Func<T> defaultValue, Func<object, T> read, Func<T, object?> write,
        Func<T, T>? normalize = null) : base(key)
    {
        _defaultValue = defaultValue;
        _read = read;
        _write = write;
        _normalize = normalize ?? (value => value);
    }

    public T Default => _normalize(_defaultValue());

    public T ReadFrom(ISettingsStore store) => Read(store.Values.TryGetValue(Key, out var stored) ? stored : null);

    internal T Read(object? stored) => _normalize(stored is null ? _defaultValue() : _read(stored));

    internal object? Write(T value) => _write(_normalize(value));

    internal override object? StoredFormOf(object? stored) => Write(Read(stored));
}
