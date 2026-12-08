using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using AwesomeAssertions;
using Xunit;

namespace Nagi.Presentation.Tests.Conventions;

public class RepoConventionTests
{
    private static readonly string Root = FindRoot();

    private static readonly HashSet<string> SkippedDirectories = ["bin", "obj", "TestResults", "node_modules"];

    private static readonly Regex UiText = new(
        @"(?<=\s)(Text|Content|Header|PlaceholderText|Title|Label|Description|ToolTipService\.ToolTip|AutomationProperties\.Name)=""([^""{][^""]*)""");

    private static readonly Regex Host = new(@"https?://([a-z0-9-]+(\.[a-z0-9-]+)*\.[a-z]{2,})", RegexOptions.IgnoreCase);

    private static readonly Dictionary<string, string> PrivacyNames = new()
    {
        ["api.deezer.com"] = "Deezer",
        ["api.listenbrainz.org"] = "ListenBrainz",
        ["coverartarchive.org"] = "Cover Art Archive",
        ["github.com"] = "GitHub",
        ["itunes.apple.com"] = "Apple Music",
        ["lrclib.net"] = "LrcLib",
        ["music.163.com"] = "NetEase",
        ["musicbrainz.org"] = "MusicBrainz",
        ["webservice.fanart.tv"] = "Fanart.tv",
        ["ws.audioscrobbler.com"] = "Last.fm",
        ["www.last.fm"] = "Last.fm",
        ["www.theaudiodb.com"] = "TheAudioDB",
        ["www.wikidata.org"] = "Wikidata",
    };

    private static readonly HashSet<string> NotContacted =
    [
        "aka.ms",
        "archive.msdn.microsoft.com",
        "listenbrainz.readthedocs.io",
        "music.example.com",
        "www.w3.org",
    ];

    private static readonly HashSet<string> AllowedMarkdown =
    [
        "README.md",
        "AGENTS.md",
        "PRIVACY.md",
        "SECURITY.md",
        ".github/pull_request_template.md",
        "src/Nagi.Core/Native/libebur128/README.md",
    ];

    [Fact]
    public void Xaml_TakesColoursAndRadiiFromResources()
    {
        ShouldBeNone(Lines(Files("src/Nagi.WinUI", "*.xaml"), (file, line) =>
            Regex.IsMatch(line, @"CornerRadius=""\d")
            || (file != "src/Nagi.WinUI/Styles/Colors.xaml" && Regex.IsMatch(line, @"""#[0-9A-Fa-f]{3,8}"""))));
    }

    [Fact]
    public void Xaml_HasNoHardCodedText()
    {
        ShouldBeNone(Lines(Files("src/Nagi.WinUI", "*.xaml"), (file, line) => UiText.Matches(line).Any(match =>
            Regex.IsMatch(match.Groups[2].Value, "[A-Za-z]{2}")
            && !(file == "src/Nagi.WinUI/MainWindow.xaml" && match.Value == @"Title=""Nagi"""))));
    }

    [Fact]
    public void WinUiTranslations_OnlyHoldSourceKeys()
    {
        var source = Keys("src/Nagi.WinUI/Strings/en-US/Resources.resw").Select(key => key.Name).ToHashSet();

        ShouldBeNone(Files("src/Nagi.WinUI/Strings", "Resources.resw")
            .SelectMany(file => Keys(file).Where(key => !source.Contains(key.Name)).Select(key => $"{file}:{key.Line}")));
    }

    [Fact]
    public void Tests_DoNotSleep()
    {
        ShouldBeNone(Lines(Files("tests", "*.cs"), (_, line) => Regex.IsMatch(line, @"Thread\.Sleep\(|Task\.Delay\((?!Timeout\.Infinite)")));
    }

    [Fact]
    public void Repo_HasNoOtherMarkdownDocs()
    {
        ShouldBeNone(Files("", "*.md").Except(AllowedMarkdown));
    }

    [Fact]
    public void Privacy_DescribesEveryContactedHost()
    {
        ShouldBeNone(Lines(Files("src", "*.cs"), (_, line) => Host.Matches(line)
            .Select(match => match.Groups[1].Value.ToLowerInvariant())
            .Any(host => !PrivacyNames.ContainsKey(host) && !NotContacted.Contains(host))));

        var privacy = File.ReadAllText(Path.Combine(Root, "PRIVACY.md"));
        ShouldBeNone(PrivacyNames.Values.Distinct().Where(name => !privacy.Contains(name, StringComparison.Ordinal)));
    }

    // Joined, as a collection assertion names only the first offender.
    private static void ShouldBeNone(IEnumerable<string> offenders) =>
        string.Join(Environment.NewLine, offenders).Should().BeEmpty();

    private static IEnumerable<string> Lines(IEnumerable<string> files, Func<string, string, bool> offends) =>
        files.SelectMany(file => File.ReadLines(Path.Combine(Root, file))
            .Select((line, index) => (line, number: index + 1))
            .Where(entry => offends(file, entry.line))
            .Select(entry => $"{file}:{entry.number}"));

    private static IEnumerable<(string Name, int Line)> Keys(string file) =>
        XDocument.Load(Path.Combine(Root, file), LoadOptions.SetLineInfo).Root!.Elements("data")
            .Select(data => ((string)data.Attribute("name")!, ((IXmlLineInfo)data).LineNumber));

    private static IEnumerable<string> Files(string directory, string pattern)
    {
        var path = Path.Combine(Root, directory);
        foreach (var file in Directory.EnumerateFiles(path, pattern))
            yield return Path.GetRelativePath(Root, file).Replace('\\', '/');

        foreach (var subdirectory in Directory.EnumerateDirectories(path))
        {
            var name = Path.GetFileName(subdirectory);
            if (SkippedDirectories.Contains(name) || (name.StartsWith('.') && name != ".github"))
                continue;
            foreach (var file in Files(Path.GetRelativePath(Root, subdirectory), pattern))
                yield return file;
        }
    }

    private static string FindRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(directory.FullName, "Nagi.sln")))
            directory = directory.Parent!;
        return directory.FullName;
    }
}
