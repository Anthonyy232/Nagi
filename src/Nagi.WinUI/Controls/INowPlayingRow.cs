using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Nagi.WinUI.Styles;

namespace Nagi.WinUI.Controls;

public interface INowPlayingRow
{
    void SetNowPlaying(bool isCurrent, bool isPlaying);

    static void HighlightTitle(TextBlock title, bool isCurrent)
    {
        if (isCurrent) title.Foreground = (Brush)Application.Current.Resources[AppResourceKeys.AccentTextBrush];
        else title.ClearValue(TextBlock.ForegroundProperty);
    }
}
