using Nagi.Core.Settings;

namespace Nagi.Core.Library;

public static class LibrarySettings
{
    /// <summary>Whether leading English articles ("the", "a", "an") are ignored when sorting by name.</summary>
    public static readonly Setting<bool> IgnoreLeadingArticlesOnSort = Setting.Value("IgnoreLeadingArticlesOnSort", true);

    /// <summary>The characters that separate several artists in one tag. Empty to not split.</summary>
    public static readonly Setting<string> ArtistSplitCharacters = Setting.Value("ArtistSplitCharacters", string.Empty);

    /// <summary>The characters that separate several genres in one tag. Empty to not split.</summary>
    public static readonly Setting<string> GenreSplitCharacters = Setting.Value("GenreSplitCharacters", string.Empty);
}
