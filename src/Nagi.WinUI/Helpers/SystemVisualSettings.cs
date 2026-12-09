using Microsoft.UI.Dispatching;
using Windows.UI.ViewManagement;

namespace Nagi.WinUI.Helpers;

internal static class SystemVisualSettings
{
    private static readonly UISettings Settings = new();
    private static readonly AccessibilitySettings Accessibility = new();

    private static readonly DispatcherQueue? UIDispatcher = DispatcherQueue.GetForCurrentThread();

    private static bool _lastHighContrast = Accessibility.HighContrast;

    static SystemVisualSettings()
    {
        Settings.AdvancedEffectsEnabledChanged += (_, _) =>
            Raise(() => TransparencyEffectsEnabledChanged?.Invoke(TransparencyEffectsEnabled));
        Settings.ColorValuesChanged += (_, _) => Raise(() =>
        {
            var highContrast = HighContrast;
            if (highContrast == _lastHighContrast) return;
            _lastHighContrast = highContrast;
            HighContrastChanged?.Invoke(highContrast);
        });
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041))
            Settings.AnimationsEnabledChanged += (_, _) =>
                Raise(() => AnimationsEnabledChanged?.Invoke(AnimationsEnabled));
    }

    public static bool AnimationsEnabled => Settings.AnimationsEnabled;

    public static bool TransparencyEffectsEnabled => Settings.AdvancedEffectsEnabled;

    public static bool HighContrast => Accessibility.HighContrast;

    public static event Action<bool>? AnimationsEnabledChanged;

    public static event Action<bool>? TransparencyEffectsEnabledChanged;

    public static event Action<bool>? HighContrastChanged;

    private static void Raise(DispatcherQueueHandler raise) => UIDispatcher?.TryEnqueue(raise);
}
