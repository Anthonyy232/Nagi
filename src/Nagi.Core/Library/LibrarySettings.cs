using Nagi.Core.Settings;

namespace Nagi.Core.Library;

public static class LibrarySettings
{
    public static readonly Setting<bool> IgnoreLeadingArticlesOnSort = Setting.Value("IgnoreLeadingArticlesOnSort", true);

    public static readonly Setting<string> ArtistSplitCharacters = Setting.Value("ArtistSplitCharacters", string.Empty);

    public static readonly Setting<string> GenreSplitCharacters = Setting.Value("GenreSplitCharacters", string.Empty);
}
