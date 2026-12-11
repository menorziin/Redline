using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Redline.Services;
using Windows.Foundation;
using Windows.UI;

namespace Redline.Controls;

// Fan curve as a graph: temperature on X, fan speed on Y, with draggable
// points. Points keep the same rules the number boxes enforce: each
// temperature is above the previous one and each speed is not below it.
public sealed partial class FanCurveEditor : Grid
{
    private const double Left = 44;   // room for the speed labels
    private const double Bottom = 26; // room for the temperature labels
    private const double Top = 10;
    private const double Right = 14;
    private const double PointSize = 14;

    private static readonly Color Accent = Color.FromArgb(0xFF, 0xE5, 0x34, 0x2B);

    private readonly Canvas _canvas = new();
    private readonly Polyline _line = new() { StrokeThickness = 2.5 };
    private readonly Polygon _fill = new();
    private readonly List<Ellipse> _dots = [];
    private readonly List<UIElement> _grid = [];
    private readonly List<(int Temp, int Speed)> _points = [];
    private IntRange _temp = new(25, 100, 1);
    private IntRange _speed = new(0, 100, 1);
    private int _dragging = -1;

    // Raised while dragging, with the index of the point that moved.
    public event EventHandler<int>? PointChanged;

    public IReadOnlyList<(int Temp, int Speed)> Points => _points;

    public FanCurveEditor()
    {
        Height = 240;
        Children.Add(_canvas);
        _canvas.Children.Add(_fill);
        _canvas.Children.Add(_line);
        SizeChanged += (_, _) => Redraw();
        ActualThemeChanged += (_, _) => Redraw();
    }

    public void SetCurve(IEnumerable<(int Temp, int Speed)> points, IntRange temp, IntRange speed)
    {
        _temp = temp;
        _speed = speed;
        _points.Clear();
        _points.AddRange(points);

        foreach (var dot in _dots)
            _canvas.Children.Remove(dot);
        _dots.Clear();
        for (int i = 0; i < _points.Count; i++)
        {
            int index = i;
            var dot = new Ellipse { Width = PointSize, Height = PointSize, StrokeThickness = 2 };
            dot.PointerPressed += (s, e) => StartDrag(dot, index, e);
            dot.PointerMoved += (s, e) => Drag(index, e);
            dot.PointerReleased += (s, e) => EndDrag(dot, e);
            dot.PointerCaptureLost += (s, e) => _dragging = -1;
            dot.PointerEntered += (s, e) => ProtectedCursor = InputSystemCursor.Create(InputSystemCursorShape.SizeAll);
            dot.PointerExited += (s, e) => { if (_dragging < 0) ProtectedCursor = null; };
            ToolTipService.SetToolTip(dot, "");
            _dots.Add(dot);
            _canvas.Children.Add(dot);
        }
        Redraw();
    }

    // Called when the number boxes change a point.
    public void UpdatePoint(int index, int temp, int speed)
    {
        if (index < 0 || index >= _points.Count)
            return;
        _points[index] = (temp, speed);
        Redraw();
    }

    private Rect Plot => new(Left, Top, Math.Max(ActualWidth - Left - Right, 1), Math.Max(ActualHeight - Top - Bottom, 1));

    private Point ToScreen(int temp, int speed)
    {
        Rect r = Plot;
        double x = r.X + (temp - _temp.Min) / (double)Math.Max(_temp.Max - _temp.Min, 1) * r.Width;
        double y = r.Y + (1 - speed / 100.0) * r.Height;
        return new Point(x, y);
    }

    private (int Temp, int Speed) FromScreen(Point p)
    {
        Rect r = Plot;
        double t = _temp.Min + (p.X - r.X) / r.Width * (_temp.Max - _temp.Min);
        double s = (1 - (p.Y - r.Y) / r.Height) * 100;
        return ((int)Math.Round(t), (int)Math.Round(s));
    }

    private void Redraw()
    {
        if (ActualWidth <= 0 || ActualHeight <= 0)
            return;
        bool dark = ActualTheme == ElementTheme.Dark;
        var gridBrush = new SolidColorBrush(dark ? Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x24, 0, 0, 0));
        var labelBrush = new SolidColorBrush(dark ? Color.FromArgb(0xB0, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0xB0, 0, 0, 0));

        foreach (var e in _grid)
            _canvas.Children.Remove(e);
        _grid.Clear();

        Rect r = Plot;
        // Speed lines every 20 %, temperature lines every 10 °C.
        for (int s = 0; s <= 100; s += 20)
        {
            double y = ToScreen(_temp.Min, s).Y;
            AddGrid(new Line { X1 = r.Left, X2 = r.Right, Y1 = y, Y2 = y, Stroke = gridBrush, StrokeThickness = 1 });
            AddLabel($"{s}%", 0, y - 8, labelBrush, Left - 8, TextAlignment.Right);
        }
        int firstTemp = (int)Math.Ceiling(_temp.Min / 10.0) * 10;
        for (int t = firstTemp; t <= _temp.Max; t += 10)
        {
            double x = ToScreen(t, 0).X;
            AddGrid(new Line { X1 = x, X2 = x, Y1 = r.Top, Y2 = r.Bottom, Stroke = gridBrush, StrokeThickness = 1 });
            AddLabel($"{t}°", x - 20, r.Bottom + 4, labelBrush, 40, TextAlignment.Center);
        }

        // Curve: flat before the first point and after the last one, which is
        // how the driver extends it.
        var line = new PointCollection();
        var fill = new PointCollection();
        if (_points.Count > 0)
        {
            line.Add(ToScreen(_temp.Min, _points[0].Speed));
            foreach (var (t, s) in _points)
                line.Add(ToScreen(t, s));
            line.Add(ToScreen(_temp.Max, _points[^1].Speed));
            foreach (var p in line)
                fill.Add(p);
            fill.Add(new Point(r.Right, r.Bottom));
            fill.Add(new Point(r.Left, r.Bottom));
        }
        _line.Points = line;
        _line.Stroke = new SolidColorBrush(Accent);
        _fill.Points = fill;
        _fill.Fill = new SolidColorBrush(Color.FromArgb(0x30, Accent.R, Accent.G, Accent.B));

        var dotFill = new SolidColorBrush(dark ? Color.FromArgb(0xFF, 0x20, 0x20, 0x20) : Colors.White);
        for (int i = 0; i < _dots.Count && i < _points.Count; i++)
        {
            Point p = ToScreen(_points[i].Temp, _points[i].Speed);
            Ellipse dot = _dots[i];
            dot.Fill = i == _dragging ? new SolidColorBrush(Accent) : dotFill;
            dot.Stroke = new SolidColorBrush(Accent);
            Canvas.SetLeft(dot, p.X - PointSize / 2);
            Canvas.SetTop(dot, p.Y - PointSize / 2);
            ToolTipService.SetToolTip(dot, $"{_points[i].Temp} °C · {_points[i].Speed}%");
        }
    }

    private void AddGrid(UIElement e)
    {
        _grid.Add(e);
        _canvas.Children.Insert(0, e); // behind the curve and the points
    }

    private void AddLabel(string text, double x, double y, Brush brush, double width, TextAlignment align)
    {
        var label = new TextBlock { Text = text, FontSize = 11, Foreground = brush, Width = width, TextAlignment = align };
        Canvas.SetLeft(label, x);
        Canvas.SetTop(label, y);
        AddGrid(label);
    }

    // No enabled check here: a Grid has no IsEnabled, and the Tuning page
    // already turns off hit testing for the whole area while the curve is off.
    private void StartDrag(Ellipse dot, int index, PointerRoutedEventArgs e)
    {
        _dragging = index;
        dot.CapturePointer(e.Pointer);
        e.Handled = true;
        Redraw();
    }

    private void Drag(int index, PointerRoutedEventArgs e)
    {
        if (_dragging != index)
            return;
        var (t, s) = FromScreen(e.GetCurrentPoint(_canvas).Position);

        // Same rules as the number boxes: temperatures strictly increase,
        // speeds never go down, and everything stays in the driver's range.
        int minT = index > 0 ? _points[index - 1].Temp + 1 : _temp.Min;
        int maxT = index < _points.Count - 1 ? _points[index + 1].Temp - 1 : _temp.Max;
        int minS = index > 0 ? _points[index - 1].Speed : _speed.Min;
        int maxS = index < _points.Count - 1 ? _points[index + 1].Speed : _speed.Max;
        minS = Math.Max(minS, _speed.Min);
        maxS = Math.Min(maxS, _speed.Max);
        t = Math.Clamp(t, Math.Min(minT, maxT), Math.Max(minT, maxT));
        s = Math.Clamp(s, Math.Min(minS, maxS), Math.Max(minS, maxS));

        if ((t, s) != _points[index])
        {
            _points[index] = (t, s);
            Redraw();
            PointChanged?.Invoke(this, index);
        }
        e.Handled = true;
    }

    private void EndDrag(Ellipse dot, PointerRoutedEventArgs e)
    {
        dot.ReleasePointerCapture(e.Pointer);
        _dragging = -1;
        Redraw();
    }
}
