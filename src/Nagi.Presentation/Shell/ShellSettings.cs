using System.Text.Json;
using Nagi.Core.Settings;

namespace Nagi.Presentation.Shell;

public static class ShellSettings
{
    /// <summary>A BCP-47 language tag, or empty to follow Windows.</summary>
    public static readonly Setting<string> Language = Setting.Value("AppLanguage", string.Empty);

    public static readonly Setting<bool> StartMinimized = Setting.Value("StartMinimizedEnabled", false);
    public static readonly Setting<bool> HideToTray = Setting.Value("HideToTrayEnabled", true);
    public static readonly Setting<bool> MinimizeToMiniPlayer = Setting.Value("MinimizeToMiniPlayerEnabled", false);

    public static readonly Setting<int> SupportPromptLaunches = Setting.Value("SupportPromptLaunches", 0);
    public static readonly Setting<bool> SupportPromptAnswered = Setting.Value("SupportPromptAnswered", false);

    public static readonly Setting<bool> RememberWindowSize = Setting.Value("RememberWindowSizeEnabled", false);

    /// <summary>In pixels. Null until a size is saved.</summary>
    public static readonly Setting<(int Width, int Height)?> LastWindowSize = IntPair("LastWindowSize");

    public static readonly Setting<bool> RememberWindowPosition = Setting.Value("RememberWindowPositionEnabled", false);

    /// <summary>In pixels. Null until a position is saved.</summary>
    public static readonly Setting<(int X, int Y)?> LastWindowPosition = IntPair("LastWindowPosition");

    // Stored as a JSON array of two numbers.
    private static Setting<(int, int)?> IntPair(string key) => new(key, () => null,
        stored => stored is string json && JsonSerializer.Deserialize<int[]>(json) is [var first, var second]
            ? (first, second)
            : null,
        pair => pair is { } value ? JsonSerializer.Serialize(new[] { value.Item1, value.Item2 }) : null);
}
