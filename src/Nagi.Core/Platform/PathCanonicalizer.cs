using System.Text;

namespace Nagi.Core.Platform;

public static class PathCanonicalizer
{
    internal const string ServerPrefix = "nagi-server:";

    public static StringComparison Comparison => OperatingSystem.IsWindows()
        ? StringComparison.OrdinalIgnoreCase
        : StringComparison.Ordinal;

    public static StringComparer Comparer => StringComparer.FromComparison(Comparison);

    // SQLite stores these keys in indexes. Their meaning must survive opening a backup on another OS.
    internal static string LibraryKey(string path)
    {
        if (IsWindowsPath(path)) return Normalize(path, '\\').ToUpperInvariant();
        if (path.StartsWith(ServerPrefix, StringComparison.Ordinal)) return path.Replace('\\', '/');
        return path.StartsWith('/') ? NormalizeUnixPath(path) : path;
    }

    internal static bool IsWindowsPath(string path) =>
        path.StartsWith(@"\\", StringComparison.Ordinal) ||
        path.Length >= 3 && char.IsAsciiLetter(path[0]) && path[1] == ':' && path[2] is '\\' or '/';

    public static string Normalize(string path) => Normalize(path, Path.DirectorySeparatorChar);

    internal static string Normalize(string path, char directorySeparator)
    {
        if (string.IsNullOrWhiteSpace(path)) return string.Empty;
        if (directorySeparator == '/') return NormalizeUnixPath(path);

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

    internal static bool IsFileDirectlyIn(string path, string directory)
    {
        var file = Path.GetFullPath(path);
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        return !Path.EndsInDirectorySeparator(file) && root.Equals(Path.GetDirectoryName(file), Comparison);
    }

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
