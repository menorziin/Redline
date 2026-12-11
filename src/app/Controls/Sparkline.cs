using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.UI;

namespace Redline.Controls;

// Small history graph for the dashboard cards: the last N samples, newest
// on the right. Usage is drawn against 0-100 so the height means something;
// temperature, power and clock sit near the top of their range in a game,
// so they zoom in on what the last minute covered (never less than
// MinSpan, or sensor noise would look like big swings).
public sealed partial class Sparkline : Grid
{
    private static readonly Color Accent = Color.FromArgb(0xFF, 0xE5, 0x34, 0x2B);

    private readonly Polyline _line = new() { StrokeThickness = 2, StrokeLineJoin = PenLineJoin.Round };
    private readonly Polygon _fill = new();
    // The whole graph area, faintly, so a history that has only just
    // started reads as "filling up" instead of a stray mark in the corner.
    private readonly Border _track = new() { CornerRadius = new CornerRadius(4) };
    private IReadOnlyList<double> _values = [];

    public int Capacity { get; set; } = 60;
    public double Maximum { get; set; } = 100;

    // 0 keeps the 0..Maximum scale; otherwise zoom in on the recent range.
    public double MinSpan { get; set; }

    public Sparkline()
    {
        Height = 36;
        Children.Add(_track);
        Children.Add(_fill);
        Children.Add(_line);
        _line.Stroke = new SolidColorBrush(Accent);
        _fill.Fill = new SolidColorBrush(Color.FromArgb(0x18, Accent.R, Accent.G, Accent.B));
        SizeChanged += (_, _) => Redraw();
        ActualThemeChanged += (_, _) => UpdateTrack();
        UpdateTrack();
    }

    private void UpdateTrack() =>
        _track.Background = new SolidColorBrush(ActualTheme == ElementTheme.Light
            ? Color.FromArgb(0x0C, 0, 0, 0)
            : Color.FromArgb(0x10, 0xFF, 0xFF, 0xFF));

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
            double min = 0, max = Math.Max(Maximum, _values.Max());
            if (MinSpan > 0)
            {
                double lo = _values.Min(), hi = _values.Max();
                double span = Math.Max(hi - lo, MinSpan);
                double mid = (lo + hi) / 2;
                min = Math.Max(0, mid - span * 0.6);
                max = min + span * 1.2;
            }
            double step = w / Math.Max(Capacity - 1, 1);
            double x0 = w - (_values.Count - 1) * step;
            for (int i = 0; i < _values.Count; i++)
            {
                double y = h - Math.Clamp((_values[i] - min) / (max - min), 0, 1) * (h - 1.5) - 0.75;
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
