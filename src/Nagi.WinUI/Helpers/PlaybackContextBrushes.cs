using Microsoft.UI.Xaml.Media;
using Nagi.Core.Model;
using Nagi.Presentation.Insights;

namespace Nagi.WinUI.Helpers;

public static class PlaybackContextBrushes
{
    private static readonly Dictionary<PlaybackContextType, Brush> Brushes = [];

    public static Brush For(PlaybackContextType type)
    {
        if (!Brushes.TryGetValue(type, out var brush))
            Brushes[type] = brush = new SolidColorBrush(PlaybackContextColors.For(type).ToWindowsColor());
        return brush;
    }
}
