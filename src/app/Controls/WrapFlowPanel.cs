using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace Redline.Controls;

// Lays its children left to right at their own width and starts a new line
// when the next one doesn't fit, like words in a paragraph (the Home page's
// feature pills). WinUI has no wrap panel of its own; VariableSizedWrapGrid
// gives every item the size of the first.
public sealed class WrapFlowPanel : Panel
{
    public double Spacing { get; set; } = 8;
    public double LineSpacing { get; set; } = 8;

    protected override Size MeasureOverride(Size availableSize)
    {
        double maxWidth = availableSize.Width;
        double x = 0, y = 0, lineHeight = 0, widest = 0;
        foreach (UIElement child in Children)
        {
            child.Measure(new Size(maxWidth, double.PositiveInfinity));
            Size size = child.DesiredSize;
            if (x > 0 && x + size.Width > maxWidth)
            {
                y += lineHeight + LineSpacing;
                x = 0;
                lineHeight = 0;
            }
            x += size.Width + Spacing;
            widest = Math.Max(widest, x - Spacing);
            lineHeight = Math.Max(lineHeight, size.Height);
        }
        return new Size(double.IsInfinity(maxWidth) ? widest : Math.Min(widest, maxWidth), y + lineHeight);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        double x = 0, y = 0, lineHeight = 0;
        foreach (UIElement child in Children)
        {
            Size size = child.DesiredSize;
            if (x > 0 && x + size.Width > finalSize.Width)
            {
                y += lineHeight + LineSpacing;
                x = 0;
                lineHeight = 0;
            }
            child.Arrange(new Rect(x, y, size.Width, size.Height));
            x += size.Width + Spacing;
            lineHeight = Math.Max(lineHeight, size.Height);
        }
        return finalSize;
    }
}
