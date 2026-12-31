using System.Text.Json;
using Nagi.Core.Settings;

namespace Nagi.Presentation.Shell;

public static class ShellSettings
{
    public static readonly Setting<string> Language = Setting.Value("AppLanguage", string.Empty);

    public static readonly Setting<bool> StartMinimized = Setting.Value("StartMinimizedEnabled", false);
    public static readonly Setting<bool> HideToTray = Setting.Value("HideToTrayEnabled", true);
    public static readonly Setting<bool> MinimizeToMiniPlayer = Setting.Value("MinimizeToMiniPlayerEnabled", false);

    public static readonly Setting<string> LastSeenVersion = Setting.Value("LastSeenVersion", string.Empty);

    public static readonly Setting<int> SupportPromptLaunches = Setting.Value("SupportPromptLaunches", 0);
    public static readonly Setting<bool> SupportPromptAnswered = Setting.Value("SupportPromptAnswered", false);

    public static readonly Setting<bool> RememberWindowSize = Setting.Value("RememberWindowSizeEnabled", false);

    public static readonly Setting<(int Width, int Height)?> LastWindowSize = IntPair("LastWindowSize");

    public static readonly Setting<bool> RememberWindowPosition = Setting.Value("RememberWindowPositionEnabled", false);

    public static readonly Setting<(int X, int Y)?> LastWindowPosition = IntPair("LastWindowPosition");

    private static Setting<(int, int)?> IntPair(string key) => new(key, () => null,
        stored => stored is string json && JsonSerializer.Deserialize(json, PresentationJsonContext.Default.Int32Array) is [var first, var second]
            ? (first, second)
            : null,
        pair => pair is { } value ? JsonSerializer.Serialize(new[] { value.Item1, value.Item2 }, PresentationJsonContext.Default.Int32Array) : null);
}
