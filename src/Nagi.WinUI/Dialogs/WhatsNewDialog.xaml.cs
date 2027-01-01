using Microsoft.UI.Xaml.Controls;
using Nagi.Presentation.Common;
using Nagi.Presentation.Resources;

namespace Nagi.WinUI.Dialogs;

public sealed partial class WhatsNewDialog : ContentDialog
{
    public WhatsNewDialog(string version)
    {
        var prefix = $"Release_{version.Replace('.', '_')}_";
        NewChanges = Strings.ResourceManager.GetString(prefix + "New", Strings.Culture);
        Improvements = Strings.ResourceManager.GetString(prefix + "Improved", Strings.Culture);
        Fixes = Strings.ResourceManager.GetString(prefix + "Fixed", Strings.Culture);

        InitializeComponent();
        Title = ResourceFormatter.Format(Strings.WhatsNew_Title, version);
    }

    public string? NewChanges { get; }
    public string? Improvements { get; }
    public string? Fixes { get; }
}
