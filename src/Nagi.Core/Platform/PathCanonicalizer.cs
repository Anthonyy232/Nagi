using System.Text;

namespace Nagi.Core.Platform;

public static class PathCanonicalizer
{
    public static StringComparison Comparison => OperatingSystem.IsWindows()
        ? StringComparison.OrdinalIgnoreCase
        : StringComparison.Ordinal;

    public static StringComparer Comparer => StringComparer.FromComparison(Comparison);

    public static string Normalize(string path) => Normalize(path, Path.DirectorySeparatorChar);

    internal static string Normalize(string path, char directorySeparator)
    {
        if (string.IsNullOrWhiteSpace(path)) return string.Empty;
        if (directorySeparator == '/') return NormalizeUnixPath(path);

        // NOCASE collation handles ASCII case but not Unicode equivalence.
        var normalized = path.Normalize(NormalizationForm.FormC);

        var isUnc = IsUncPath(normalized);
        normalized = normalized.Replace('/', '\\');

        var rest = isUnc ? normalized[2..] : normalized;
        while (rest.Contains(@"\\"))
            rest = rest.Replace(@"\\", @"\");
        normalized = isUnc ? @"\\" + rest : rest;

        var hasDrive = normalized.Length >= 2 && normalized[1] == ':' && char.IsLetter(normalized[0]);
        if (hasDrive && !char.IsUpper(normalized[0]))
            normalized = char.ToUpperInvariant(normalized[0]) + normalized[1..];

        var isDriveRoot = hasDrive && normalized.Length == 3 && normalized[2] == '\\';
        return isDriveRoot ? normalized : normalized.TrimEnd('\\');
    }

    private static string NormalizeUnixPath(string path)
    {
        while (path.Contains("//"))
            path = path.Replace("//", "/");
        return path.Length > 1 ? path.TrimEnd('/') : path;
    }

    public static string NormalizeDirectoryPath(string path) =>
        Path.TrimEndingDirectorySeparator(path.Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar));

    public static bool IsSameOrInside(ReadOnlySpan<char> path, ReadOnlySpan<char> directory)
    {
        return path.StartsWith(directory, Comparison) &&
               (path.Length == directory.Length || Path.EndsInDirectorySeparator(directory) ||
                path[directory.Length] == Path.DirectorySeparatorChar);
    }

    public static bool IsUncPath(string path)
    {
        if (string.IsNullOrEmpty(path)) return false;
        return path.StartsWith(@"\\", StringComparison.Ordinal) || path.StartsWith("//", StringComparison.Ordinal);
    }
}
