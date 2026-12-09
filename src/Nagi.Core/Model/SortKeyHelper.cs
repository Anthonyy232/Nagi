using System.Globalization;

namespace Nagi.Core.Model;

internal static class SortKeyHelper
{
    private static readonly string[] LeadingArticles = { "the ", "a ", "an " };

    public static string Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;

        var trimmed = value.Trim();
        foreach (var article in LeadingArticles)
        {
            if (trimmed.Length > article.Length &&
                trimmed.StartsWith(article, StringComparison.OrdinalIgnoreCase))
            {
                trimmed = trimmed[article.Length..].Trim();
                break;
            }
        }

        return trimmed.ToLower(CultureInfo.InvariantCulture);
    }
}
