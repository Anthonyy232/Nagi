using Microsoft.UI.Xaml.Controls;

namespace Nagi.WinUI.Controls;

public interface ICustomTitleBarProvider
{
    TitleBar GetAppTitleBarElement();

    bool ShowsCaptionButtons => true;
}
