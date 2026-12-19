using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace Nagi.Core.Lyrics.Romanization;

internal abstract class RomanizationProvider<TRules> : IRomanizationProvider where TRules : class
{
    public abstract string EngineId { get; }

    public abstract string RulesFileName { get; }

    public abstract bool Supports(string text);

    protected abstract JsonTypeInfo<TRules> RulesJson { get; }

    public object ParseRules(string json) =>
        JsonSerializer.Deserialize(json, RulesJson)
        ?? throw new JsonException("Romanization rules must be a JSON object.");

    public string Romanize(string text, object rules) => Romanize(text, (TRules)rules);

    protected abstract string Romanize(string text, TRules rules);

    protected static string NormalizePunctuationSpacing(string text)
    {
        return text
            .Replace(" ,", ",", StringComparison.Ordinal)
            .Replace(" .", ".", StringComparison.Ordinal)
            .Replace(" !", "!", StringComparison.Ordinal)
            .Replace(" ?", "?", StringComparison.Ordinal);
    }
}

internal sealed class RomanizationPatterns : Dictionary<string, string>
{
    private Dictionary<char, KeyValuePair<string, string>[]>? _byInitial;

    public bool TryMatchLongest(ReadOnlySpan<char> text, out int matchedLength, out string replacement)
    {
        _byInitial ??= this.Where(pair => pair.Key.Length > 0)
            .GroupBy(pair => pair.Key[0])
            .ToDictionary(group => group.Key, group => group.OrderByDescending(pair => pair.Key.Length).ToArray());
        if (!text.IsEmpty && _byInitial.TryGetValue(text[0], out var candidates))
        {
            foreach (var (key, value) in candidates)
            {
                if (!text.StartsWith(key, StringComparison.Ordinal)) continue;
                matchedLength = key.Length;
                replacement = value;
                return true;
            }
        }

        matchedLength = 0;
        replacement = string.Empty;
        return false;
    }
}
