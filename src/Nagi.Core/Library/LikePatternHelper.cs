using Nagi.Core.Platform;
using System.Text;

namespace Nagi.Core.Library;

internal static class LikePatternHelper
{
    public const string EscapeCharacter = "!";

    public static string? SearchPattern(string? searchTerm) =>
        TextNormalizer.Normalize(searchTerm) is { } term ? $"%{Escape(term)}%" : null;

    public static string Escape(string value) =>
        value.ToLowerInvariant()
            .Replace(EscapeCharacter, EscapeCharacter + EscapeCharacter, StringComparison.Ordinal)
            .Replace("%", EscapeCharacter + "%", StringComparison.Ordinal)
            .Replace("_", EscapeCharacter + "_", StringComparison.Ordinal);

    private static readonly (char Source, char Lower)[] LowercasePairs = BuildLowercasePairs();

    public static string? LowercaseFilter(string? pattern, bool alternate)
    {
        if (pattern is null) return null;
        if (pattern.AsSpan().ContainsAnyInRange('\uD800', '\uDFFF')) return alternate ? null : "*[\U00010000-\U0010FFFF]*";

        StringBuilder? matches = null;
        foreach (var (source, lower) in LowercasePairs)
            if (pattern.Contains(lower)) (matches ??= new StringBuilder()).Append(source);

        var index = pattern.AsSpan().IndexOfAnyExceptInRange('\0', '\u007F');
        if (matches is { Length: > 1 } && index >= 0)
        {
            var required = pattern[index];
            matches.Clear().Append(required);
            foreach (var (source, lower) in LowercasePairs)
                if (lower == required) matches.Append(source);
        }

        return matches?.Length switch
        {
            null => null,
            1 => alternate ? null : $"*{matches[0]}*",
            2 => $"*{matches[alternate ? 1 : 0]}*",
            _ => alternate ? null : $"*[{matches}]*"
        };
    }

    private static (char, char)[] BuildLowercasePairs()
    {
        var pairs = new List<(char, char)>();
        for (var i = 128; i <= char.MaxValue; i++)
        {
            var lower = char.ToLowerInvariant((char)i);
            if (lower != i) pairs.Add(((char)i, lower));
        }
        return pairs.ToArray();
    }

    public static bool Matches(string? text, string pattern) => throw new NotSupportedException();
}
