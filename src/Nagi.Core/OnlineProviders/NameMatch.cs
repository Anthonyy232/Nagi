using System.Globalization;
using System.Text.RegularExpressions;

namespace Nagi.Core.OnlineProviders;

internal static partial class NameMatch
{
    private const CompareOptions LooseOptions = CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace |
                                                CompareOptions.IgnoreSymbols | CompareOptions.IgnoreWidth |
                                                CompareOptions.IgnoreKanaType;

    public static bool AreEquivalent(string? first, string? second)
    {
        if (string.IsNullOrWhiteSpace(first) || string.IsNullOrWhiteSpace(second)) return false;

        if (!first.Any(char.IsLetterOrDigit) || !second.Any(char.IsLetterOrDigit))
            return string.Equals(first.Trim(), second.Trim(), StringComparison.OrdinalIgnoreCase);

        return CultureInfo.InvariantCulture.CompareInfo.Compare(first, second, LooseOptions) == 0;
    }

    public static bool AreSameAlbum(string? first, string? second) =>
        AreEquivalent(first is null ? null : WithoutEditionLabel(first), second is null ? null : WithoutEditionLabel(second));

    public static string WithoutEditionLabel(string title)
    {
        var stripped = EditionSuffixRegex().Replace(title, string.Empty);
        return string.IsNullOrWhiteSpace(stripped) ? title : stripped;
    }

    [GeneratedRegex(@"(\s*(\([^()]*\)|\[[^\[\]]*\])|\s+-\s+(Single|EP))+\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex EditionSuffixRegex();
}
