using Nagi.Core.Platform;

namespace Nagi.Core.Library;

/// <summary>
///     How every search matches text: it contains the term, ignoring case, with wildcard characters taken literally.
/// </summary>
internal static class LikePatternHelper
{
    public const string EscapeCharacter = "!";

    /// <summary>The pattern <see cref="Matches" /> takes for <paramref name="searchTerm" />, or null for a blank one.</summary>
    public static string? SearchPattern(string? searchTerm)
    {
        if (TextNormalizer.Normalize(searchTerm) is not { } term) return null;
        var escaped = term.ToLowerInvariant()
            .Replace(EscapeCharacter, EscapeCharacter + EscapeCharacter, StringComparison.Ordinal)
            .Replace("%", EscapeCharacter + "%", StringComparison.Ordinal)
            .Replace("_", EscapeCharacter + "_", StringComparison.Ordinal);
        return $"%{escaped}%";
    }

    /// <summary>
    ///     Whether <paramref name="text" /> contains the term <paramref name="pattern" /> was made from; for queries only.
    /// </summary>
    public static bool Matches(string? text, string pattern) => throw new NotSupportedException();
}
