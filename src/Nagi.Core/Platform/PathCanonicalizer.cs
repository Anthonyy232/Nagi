using System.Text;

namespace Nagi.Core.Platform;

public static class PathCanonicalizer
{
    public static string Normalize(string path) => Normalize(path, Path.DirectorySeparatorChar);

    internal static string Normalize(string path, char directorySeparator)
    {
        if (string.IsNullOrWhiteSpace(path)) return string.Empty;

        // Unicode NFC — collapses multi-byte variants (e.g., é as NFD vs NFC).
        // NOCASE collation handles ASCII case but not Unicode equivalence.
        var normalized = path.Normalize(NormalizationForm.FormC);
        if (directorySeparator == '/') return NormalizeUnixPath(normalized);

        var isUnc = IsUncPath(normalized);
        normalized = normalized.Replace('/', '\\');

        var rest = isUnc ? normalized[2..] : normalized;
        while (rest.Contains(@"\\"))
            rest = rest.Replace(@"\\", @"\");
        normalized = isUnc ? @"\\" + rest : rest;

        // A drive-relative path such as "C:" has different Windows semantics from the
        // drive root "C:\\". Preserve the separator for drive roots while continuing to
        // collapse trailing separators everywhere else.
        var isDriveRoot = normalized.Length == 3
                          && char.IsLetter(normalized[0])
                          && normalized[1] == ':'
                          && normalized[2] == '\\';
        if (!isDriveRoot)
            normalized = normalized.TrimEnd('\\', '/');

        if (normalized.Length >= 2 && normalized[1] == ':' && char.IsLetter(normalized[0]))
        {
            normalized = char.ToUpperInvariant(normalized[0]) + normalized.Substring(1);
        }

        return normalized;
    }

    private static string NormalizeUnixPath(string path)
    {
        while (path.Contains("//"))
            path = path.Replace("//", "/");
        return path.Length > 1 ? path.TrimEnd('/') : path;
    }

    public static string NormalizeDirectoryPath(string path) =>
        Path.TrimEndingDirectorySeparator(path.Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar));

    public static bool IsSameOrInside(string path, string directory)
    {
        if (path.Equals(directory, StringComparison.OrdinalIgnoreCase)) return true;
        var prefix = Path.EndsInDirectorySeparator(directory) ? directory : directory + Path.DirectorySeparatorChar;
        return path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsUncPath(string path)
    {
        if (string.IsNullOrEmpty(path)) return false;
        return path.StartsWith(@"\\", StringComparison.Ordinal) || path.StartsWith("//", StringComparison.Ordinal);
    }
}
