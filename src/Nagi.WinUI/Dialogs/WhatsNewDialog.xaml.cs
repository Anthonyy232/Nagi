using Microsoft.UI.Xaml.Controls;
using Nagi.Presentation.Common;
using Nagi.Presentation.Resources;

namespace Nagi.WinUI.Dialogs;

public sealed partial class WhatsNewDialog : ContentDialog
{
    public WhatsNewDialog(string version)
    {
        InitializeComponent();
        Title = ResourceFormatter.Format(Strings.WhatsNew_Title, version);
    }
}
