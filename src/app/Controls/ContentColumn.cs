using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace Redline.Controls;

// The pages' content column: as wide as the page, up to MaxContentWidth,
// and centered in what's left.
//
// The usual way, a StackPanel with MaxWidth and HorizontalAlignment
// Stretch, goes wrong in WinUI when the panel wants less width than its
// maximum: it gets the maximum width but is centered by the width it
// wanted, so it ends up shifted right and cut off (seen after shrinking
// the window, Graphics: 900 wide, wanted 575, placed at 180 in a 934 wide
// page). Here the width is worked out and the child placed by hand.
public sealed class ContentColumn : Panel
{
    public static readonly DependencyProperty MaxContentWidthProperty = DependencyProperty.Register(
        nameof(MaxContentWidth), typeof(double), typeof(ContentColumn),
        new PropertyMetadata(900.0, (d, _) => ((ContentColumn)d).InvalidateMeasure()));

    public double MaxContentWidth
    {
        get => (double)GetValue(MaxContentWidthProperty);
        set => SetValue(MaxContentWidthProperty, value);
    }

    private double ColumnWidth(double available) =>
        double.IsInfinity(available) ? MaxContentWidth : Math.Min(available, MaxContentWidth);

    protected override Size MeasureOverride(Size availableSize)
    {
        double width = ColumnWidth(availableSize.Width);
        double height = 0;
        foreach (UIElement child in Children)
        {
            child.Measure(new Size(width, availableSize.Height));
            height = Math.Max(height, child.DesiredSize.Height);
        }
        // Wants the whole width it was offered, so whatever holds it gives
        // it all and the centering below is done against the real width.
        return new Size(double.IsInfinity(availableSize.Width) ? width : availableSize.Width, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        double width = ColumnWidth(finalSize.Width);
        double x = Math.Max(0, (finalSize.Width - width) / 2);
        foreach (UIElement child in Children)
            child.Arrange(new Rect(x, 0, width, finalSize.Height));
        return finalSize;
    }
}
