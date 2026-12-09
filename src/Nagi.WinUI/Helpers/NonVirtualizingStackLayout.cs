using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace Nagi.WinUI.Helpers;

public sealed class NonVirtualizingStackLayout : NonVirtualizingLayout
{
    protected override Size MeasureOverride(NonVirtualizingLayoutContext context, Size availableSize)
    {
        var totalHeight = 0.0;
        var maxWidth = 0.0;

        foreach (var child in context.Children)
        {
            child.Measure(availableSize);
            totalHeight += child.DesiredSize.Height;
            maxWidth = Math.Max(maxWidth, child.DesiredSize.Width);
        }

        return new Size(
            double.IsInfinity(availableSize.Width) ? maxWidth : availableSize.Width,
            totalHeight);
    }

    protected override Size ArrangeOverride(NonVirtualizingLayoutContext context, Size finalSize)
    {
        var y = 0.0;

        foreach (var child in context.Children)
        {
            var childHeight = child.DesiredSize.Height;
            child.Arrange(new Rect(0, y, finalSize.Width, childHeight));
            y += childHeight;
        }

        return new Size(finalSize.Width, y);
    }
}
