using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.UI;

namespace Redline.Controls;

// Small history graph for the dashboard cards: the last N samples, newest
// on the right, scaled to a fixed maximum so the height means something
// (a 50 % usage line sits halfway up, not at the top).
public sealed partial class Sparkline : Grid
{
    private static readonly Color Accent = Color.FromArgb(0xFF, 0xE5, 0x34, 0x2B);

    private readonly Polyline _line = new() { StrokeThickness = 1.5, StrokeLineJoin = PenLineJoin.Round };
    private readonly Polygon _fill = new();
    private IReadOnlyList<double> _values = [];

    public int Capacity { get; set; } = 60;
    public double Maximum { get; set; } = 100;

    public Sparkline()
    {
        Height = 36;
        Children.Add(_fill);
        Children.Add(_line);
        _line.Stroke = new SolidColorBrush(Accent);
        _fill.Fill = new SolidColorBrush(Color.FromArgb(0x38, Accent.R, Accent.G, Accent.B));
        SizeChanged += (_, _) => Redraw();
    }

    public void SetValues(IReadOnlyList<double> values)
    {
        _values = values;
        Redraw();
    }

    private void Redraw()
    {
        double w = ActualWidth, h = ActualHeight;
        var line = new PointCollection();
        var fill = new PointCollection();
        if (w > 0 && h > 0 && _values.Count > 0)
        {
            // Highest value seen can go past the nominal maximum (power spikes,
            // boost clocks); grow the scale instead of clipping the line.
            double max = Math.Max(Maximum, _values.Max());
            double step = w / Math.Max(Capacity - 1, 1);
            double x0 = w - (_values.Count - 1) * step;
            for (int i = 0; i < _values.Count; i++)
            {
                double y = h - Math.Clamp(_values[i] / max, 0, 1) * (h - 1.5) - 0.75;
                line.Add(new Point(x0 + i * step, y));
            }
            foreach (var p in line)
                fill.Add(p);
            fill.Add(new Point(w, h));
            fill.Add(new Point(x0, h));
        }
        _line.Points = line;
        _fill.Points = fill;
    }
}
