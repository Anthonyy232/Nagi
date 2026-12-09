using Nagi.Core.Model;
using System.Text.Json;
using Nagi.Core.Platform;

namespace Nagi.Core.Library;

public static class SongTags
{
    public const int MaxValueLength = 1000;

    public static string? NormalizeName(string? name) =>
        TextNormalizer.Normalize(name?.Replace("\"", string.Empty).Replace("\\", string.Empty))?.ToUpperInvariant();

    public static string? Serialize(IReadOnlyDictionary<string, string> tags) =>
        tags.Count == 0 ? null : JsonSerializer.Serialize(tags, CoreJsonContext.Default.IReadOnlyDictionaryStringString);

    public static IReadOnlyDictionary<string, string> Parse(string? json) =>
        json is null ? new Dictionary<string, string>() : JsonSerializer.Deserialize(json, CoreJsonContext.Default.DictionaryStringString)!;

    internal static string PathOf(string name) => $"$.\"{name}\"";
}
