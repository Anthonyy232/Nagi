using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;

namespace Nagi.Core.Platform;

public static partial class UrlRedaction
{
    public static string RemoveCredentials(string text) =>
        TheAudioDbKeyRegex().Replace(RemoveQueries(text), "$1…");

    [GeneratedRegex(@"(/api/v1/json/)[^/\s""'<>?]+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TheAudioDbKeyRegex();

    [return: NotNullIfNotNull(nameof(text))]
    public static string? RemoveQueries(string? text) => text is null ? null : UrlQueryRegex().Replace(text, "?…");

    [GeneratedRegex(@"\?[^\s""'<>=?]*=[^\s""'<>]*", RegexOptions.CultureInvariant)]
    private static partial Regex UrlQueryRegex();
}
