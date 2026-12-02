namespace Nagi.Core.Platform;

internal static class FileNameHelper
{
    public static string SanitizeFileName(string name, string? fallback = null)
    {
        fallback ??= Resources.Strings.UnknownFilename;
        if (string.IsNullOrWhiteSpace(name))
            return fallback;

        var invalidChars = Path.GetInvalidFileNameChars();
        var sanitized = new string(name.Where(c => !invalidChars.Contains(c)).ToArray());
        return TextNormalizer.Normalize(sanitized) ?? fallback;
    }
}
