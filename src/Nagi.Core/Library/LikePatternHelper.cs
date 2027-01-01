namespace Nagi.Core.Library;

internal static class LikePatternHelper
{
    public const string EscapeCharacter = "!";

    public static string? SearchPattern(string? searchTerm) =>
        string.IsNullOrWhiteSpace(searchTerm) ? null : $"%{Escape(LibrarySearch.Fold(searchTerm.Trim()))}%";

    public static string Escape(string value) =>
        value
            .Replace(EscapeCharacter, EscapeCharacter + EscapeCharacter, StringComparison.Ordinal)
            .Replace("%", EscapeCharacter + "%", StringComparison.Ordinal)
            .Replace("_", EscapeCharacter + "_", StringComparison.Ordinal);

    public static bool MatchesRule(string? text, string pattern) => throw new NotSupportedException();

    public static bool Matches(string? text, string pattern) => throw new NotSupportedException();
}
