using System.Buffers;

namespace Nagi.Core.Platform;

internal static class FileNameHelper
{
    private static readonly SearchValues<char> InvalidCharacters = SearchValues.Create("<>:\"/\\|?*");

    public static string SanitizeFileName(string name, string? fallback = null)
    {
        fallback ??= Resources.Strings.UnknownFilename;
        if (string.IsNullOrWhiteSpace(name))
            return fallback;

        if (name.AsSpan().ContainsAny(InvalidCharacters) || name.AsSpan().ContainsAnyInRange('\0', '\u001f'))
            name = new string(name.Where(c => c >= ' ' && !InvalidCharacters.Contains(c)).ToArray());
        return TextNormalizer.Normalize(name) ?? fallback;
    }
}
