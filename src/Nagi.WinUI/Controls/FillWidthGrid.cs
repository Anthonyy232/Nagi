using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace Nagi.WinUI.Controls;

public sealed class FillWidthGrid : Grid
{
    protected override Size MeasureOverride(Size availableSize)
    {
        var desired = base.MeasureOverride(availableSize);
        return double.IsInfinity(availableSize.Width) ? desired : new Size(availableSize.Width, desired.Height);
    }
}
