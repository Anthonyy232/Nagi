using System.Globalization;

namespace Nagi.Core.Model;

public static class ArtworkUri
{
    public static string? Versioned(string? path, DateTime? modifiedUtc)
    {
        if (string.IsNullOrEmpty(path)) return null;
        if (modifiedUtc is not { } modified) return path;

        var version = "v=" + modified.Ticks.ToString(CultureInfo.InvariantCulture);
        if (!Uri.TryCreate(path, UriKind.Absolute, out var uri)) return $"{path}?{version}";
        return uri.Query.Length > 0
            ? $"{uri.GetLeftPart(UriPartial.Query)}&{version}{uri.Fragment}"
            : $"{uri.GetLeftPart(UriPartial.Path)}?{version}{uri.Fragment}";
    }
}
