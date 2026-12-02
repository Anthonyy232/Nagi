using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Nagi.Presentation.Common;

namespace Nagi.WinUI.Helpers;

public sealed class HeaderedListTemplateSelector : DataTemplateSelector
{
    public DataTemplate? HeaderTemplate { get; set; }
    public DataTemplate? SongTemplate { get; set; }

    protected override DataTemplate? SelectTemplateCore(object item) =>
        item is IListHeader ? HeaderTemplate : SongTemplate;
}

public sealed class HeaderedListStyleSelector : StyleSelector
{
    public Style? HeaderStyle { get; set; }
    public Style? SongStyle { get; set; }

    protected override Style? SelectStyleCore(object item, DependencyObject container) =>
        item is IListHeader ? HeaderStyle : SongStyle;
}
