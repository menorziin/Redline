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
//
// Compact and read-only, it is the small preview on the Tuning page's
// Performance tab: no labels, small points, nothing to drag.
public sealed partial class FanCurveEditor : Grid
{
    private double Left => _compact ? 8 : 44;    // room for the speed labels
    private double Bottom => _compact ? 8 : 26;  // room for the temperature labels
    private double Top => _compact ? 8 : 10;
    private double Right => _compact ? 8 : 14;
    private double PointSize => _compact ? 8 : 14;

    private static readonly Color Accent = Color.FromArgb(0xFF, 0xE5, 0x34, 0x2B);
    // RedlineInfoBrush: the live temperature line.
    private static readonly Color Live = Color.FromArgb(0xFF, 0x5B, 0x8C, 0xFF);

    private readonly Canvas _canvas = new();
    private readonly Polyline _line = new() { StrokeThickness = 2.5 };
    private readonly Polygon _fill = new();
    private readonly List<Ellipse> _dots = [];
    private readonly List<UIElement> _grid = [];
    private readonly List<(int Temp, int Speed)> _points = [];
    private IntRange _temp = new(25, 100, 1);
    private IntRange _speed = new(0, 100, 1);
    private int _dragging = -1;
    private bool _compact;
    private bool _readOnly;
    private double? _liveTemp;
    private readonly Line _liveLine = new() { StrokeThickness = 1.5, Visibility = Visibility.Collapsed };
    private readonly TextBlock _liveLabel = new() { FontSize = 11, Visibility = Visibility.Collapsed };

    // Raised while dragging, with the index of the point that moved.
    public event EventHandler<int>? PointChanged;

    public IReadOnlyList<(int Temp, int Speed)> Points => _points;

    // No labels and smaller points, for a preview.
    public bool Compact
    {
        get => _compact;
        set
        {
            _compact = value;
            Redraw();
        }
    }

    // Shows the curve only: the points cannot be dragged.
    public bool IsReadOnly
    {
        get => _readOnly;
        set
        {
            _readOnly = value;
            IsHitTestVisible = !value;
        }
    }

    // The temperature the GPU is at now (°C), drawn as a dashed line across
    // the curve; null hides it.
    public double? LiveTemperature
    {
        get => _liveTemp;
        set
        {
            _liveTemp = value;
            Redraw();
        }
    }

    public FanCurveEditor()
    {
        Height = 240;
        Children.Add(_canvas);
        _canvas.Children.Add(_fill);
        _canvas.Children.Add(_liveLine);
        _canvas.Children.Add(_liveLabel);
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
        for (int s = 0; s <= 100; s += _compact ? 25 : 20)
        {
            double y = ToScreen(_temp.Min, s).Y;
            if (_compact && (s == 0 || s == 100))
                continue; // the well's own edges
            AddGrid(new Line { X1 = r.Left, X2 = r.Right, Y1 = y, Y2 = y, Stroke = gridBrush, StrokeThickness = 1 });
            if (!_compact)
                AddLabel($"{s}%", 0, y - 8, labelBrush, Left - 8, TextAlignment.Right);
        }
        int firstTemp = (int)Math.Ceiling(_temp.Min / 10.0) * 10;
        for (int t = firstTemp; !_compact && t <= _temp.Max; t += 10)
        {
            double x = ToScreen(t, 0).X;
            AddGrid(new Line { X1 = x, X2 = x, Y1 = r.Top, Y2 = r.Bottom, Stroke = gridBrush, StrokeThickness = 1 });
            AddLabel($"{t}°", x - 20, r.Bottom + 4, labelBrush, 40, TextAlignment.Center);
        }

        // Where the GPU is now: the driver's curve follows this reading.
        if (_liveTemp is double live)
        {
            double span = Math.Max(_temp.Max - _temp.Min, 1);
            double x = r.X + Math.Clamp((live - _temp.Min) / span, 0, 1) * r.Width;
            var liveBrush = new SolidColorBrush(Live);
            _liveLine.X1 = x;
            _liveLine.X2 = x;
            _liveLine.Y1 = r.Top;
            _liveLine.Y2 = r.Bottom;
            _liveLine.Stroke = liveBrush;
            _liveLine.StrokeDashArray = new DoubleCollection { 3, 3 };
            _liveLine.Visibility = Visibility.Visible;
            _liveLabel.Text = $"{live:0} °C";
            _liveLabel.Foreground = liveBrush;
            // Next to the line, on whichever side has room.
            Canvas.SetLeft(_liveLabel, x + 48 > r.Right ? x - 44 : x + 4);
            Canvas.SetTop(_liveLabel, r.Top);
            _liveLabel.Visibility = _compact ? Visibility.Collapsed : Visibility.Visible;
        }
        else
        {
            _liveLine.Visibility = Visibility.Collapsed;
            _liveLabel.Visibility = Visibility.Collapsed;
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
        _line.StrokeThickness = _compact ? 2 : 2.5;
        _line.Stroke = new SolidColorBrush(Accent);
        _fill.Points = fill;
        _fill.Fill = new SolidColorBrush(Color.FromArgb(0x30, Accent.R, Accent.G, Accent.B));

        var dotFill = new SolidColorBrush(dark ? Color.FromArgb(0xFF, 0x20, 0x20, 0x20) : Colors.White);
        for (int i = 0; i < _dots.Count && i < _points.Count; i++)
        {
            Point p = ToScreen(_points[i].Temp, _points[i].Speed);
            Ellipse dot = _dots[i];
            dot.Width = PointSize;
            dot.Height = PointSize;
            if (_compact)
            {
                // Plain light dots, as small as the line allows.
                dot.Fill = new SolidColorBrush(Color.FromArgb(0xFF, 0xF2, 0xF2, 0xF3));
                dot.StrokeThickness = 0;
            }
            else
            {
                dot.Fill = i == _dragging ? new SolidColorBrush(Accent) : dotFill;
                dot.Stroke = new SolidColorBrush(Accent);
                dot.StrokeThickness = 2;
            }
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
