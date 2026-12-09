using System.Text.Json;
using AwesomeAssertions;
using Nagi.Core.Settings;
using Nagi.Presentation.Navigation;
using Nagi.Presentation.Player;
using Nagi.Presentation.Shell;
using Xunit;

namespace Nagi.Presentation.Tests.Settings;

public class JsonFormatTests
{
    private static readonly Dictionary<string, (Func<string> SourceGenerated, Func<string> Reflection)> WrittenShapes = new()
    {
        ["window size"] = (
            () => StoredAfterSet(ShellSettings.LastWindowSize, (1280, 720)),
            () => JsonSerializer.Serialize(new[] { 1280, 720 }, TestJson.Reflection)),
        ["window position"] = (
            () => StoredAfterSet(ShellSettings.LastWindowPosition, (-1920, 0)),
            () => JsonSerializer.Serialize(new[] { -1920, 0 }, TestJson.Reflection)),
        ["navigation items"] = (
            () => StoredAfterSet(NavigationSettings.NavigationItems, NavigationSettings.NavigationItems.Default),
            () => JsonSerializer.Serialize(NavigationSettings.NavigationItems.Default, TestJson.Reflection)),
        ["player buttons"] = (
            () => StoredAfterSet(PlayerSettings.PlayerButtons, PlayerSettings.PlayerButtons.Default),
            () => JsonSerializer.Serialize(PlayerSettings.PlayerButtons.Default, TestJson.Reflection)),
        ["queue display"] = (
            () => StoredAfterSet(PlayerSettings.QueueDisplay, CustomQueueDisplay()),
            () => JsonSerializer.Serialize(CustomQueueDisplay(), TestJson.Reflection))
    };

    private static readonly Dictionary<string, (Func<object?> SourceGenerated, Func<object?> Reflection)> ReadShapes = new()
    {
        ["window size"] = (
            () => StoredSetting(ShellSettings.LastWindowSize, "[1280,720]")?.ToString(),
            () => JsonSerializer.Deserialize<int[]>("[1280,720]", TestJson.Reflection) is [var width, var height]
                ? (width, height).ToString()
                : null),
        ["navigation items"] = (
            () => JsonSerializer.Deserialize(SavedNavigationItems, PresentationJsonContext.Default.ListNavigationItemSetting),
            () => JsonSerializer.Deserialize<List<NavigationItemSetting>>(SavedNavigationItems, TestJson.Reflection)),
        ["player buttons"] = (
            () => JsonSerializer.Deserialize(SavedPlayerButtons, PresentationJsonContext.Default.ListPlayerButtonSetting),
            () => JsonSerializer.Deserialize<List<PlayerButtonSetting>>(SavedPlayerButtons, TestJson.Reflection)),
        ["queue display"] = (
            () => JsonSerializer.Deserialize(SavedQueueDisplay, PresentationJsonContext.Default.QueueDisplaySettings),
            () => JsonSerializer.Deserialize<QueueDisplaySettings>(SavedQueueDisplay, TestJson.Reflection))
    };

    private const string SavedNavigationItems = """
        [{"IsEnabled":false,"Tag":"Albums","DisplayName":"Alben","Icon":5},{"IsEnabled":true,"Tag":"Library","DisplayName":"Bibliothek","Icon":1}]
        """;

    private const string SavedPlayerButtons = """
        [{"IsEnabled":true,"Id":"Shuffle","DisplayName":"Shuffle","Icon":9},{"IsEnabled":false,"Id":"Separator","DisplayName":"Divider","Icon":0}]
        """;

    private const string SavedQueueDisplay = """
        {"ShowArtist":false,"ShowDuration":true,"ShowTrackCount":true,"ShowPosition":true,"ShowGenre":false,"ShowTotalDuration":true}
        """;

    public static TheoryData<string> WrittenShapeNames => NamesOf(WrittenShapes.Keys);

    public static TheoryData<string> ReadShapeNames => NamesOf(ReadShapes.Keys);

    [Theory]
    [MemberData(nameof(WrittenShapeNames))]
    public void SourceGeneratedJson_WritesWhatTheReflectionSerializerWrote(string shape)
    {
        var (sourceGenerated, reflection) = WrittenShapes[shape];

        sourceGenerated().Should().Be(reflection());
    }

    [Theory]
    [MemberData(nameof(ReadShapeNames))]
    public void SourceGeneratedJson_ReadsWhatTheReflectionSerializerRead(string shape)
    {
        var (sourceGenerated, reflection) = ReadShapes[shape];

        var read = sourceGenerated();

        read.Should().NotBeNull();
        JsonSerializer.Serialize(read, TestJson.Reflection).Should().Be(JsonSerializer.Serialize(reflection(), TestJson.Reflection));
    }

    private static TheoryData<string> NamesOf(IEnumerable<string> names)
    {
        var data = new TheoryData<string>();
        foreach (var name in names) data.Add(name);
        return data;
    }

    private static string StoredAfterSet<T>(Setting<T> setting, T value)
    {
        var values = new Dictionary<string, object>();
        TestSettings.Create(values).Set(setting, value);
        return (string)values[setting.Key];
    }

    private static object? StoredSetting<T>(Setting<T> setting, string stored) =>
        TestSettings.Create(new Dictionary<string, object> { [setting.Key] = stored }).Get(setting);

    private static QueueDisplaySettings CustomQueueDisplay() => new() { ShowArtist = false, ShowGenre = true, ShowPosition = true };
}
