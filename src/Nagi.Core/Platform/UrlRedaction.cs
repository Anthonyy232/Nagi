using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;

namespace Nagi.Core.Platform;

public static partial class UrlRedaction
{
    [return: NotNullIfNotNull(nameof(text))]
    public static string? RemoveQueries(string? text) => text is null ? null : UrlQueryRegex().Replace(text, "?…");

    [GeneratedRegex(@"\?[^\s""'<>=?]*=[^\s""'<>]*", RegexOptions.CultureInvariant)]
    private static partial Regex UrlQueryRegex();
}
