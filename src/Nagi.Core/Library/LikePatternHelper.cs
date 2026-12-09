using Nagi.Core.Platform;

namespace Nagi.Core.Library;

internal static class LikePatternHelper
{
    public const string EscapeCharacter = "!";

    public static string? SearchPattern(string? searchTerm)
    {
        if (TextNormalizer.Normalize(searchTerm) is not { } term) return null;
        var escaped = term.ToLowerInvariant()
            .Replace(EscapeCharacter, EscapeCharacter + EscapeCharacter, StringComparison.Ordinal)
            .Replace("%", EscapeCharacter + "%", StringComparison.Ordinal)
            .Replace("_", EscapeCharacter + "_", StringComparison.Ordinal);
        return $"%{escaped}%";
    }

    public static bool Matches(string? text, string pattern) => throw new NotSupportedException();
}
