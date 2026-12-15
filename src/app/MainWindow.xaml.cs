using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Redline.Localization;
using Redline.Pages;
using Redline.Services;

namespace Redline;

public sealed partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();

        // A solid dark window, the same everywhere (no Mica tint from the
        // wallpaper).
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);

        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "redline.ico"));
        // A tool window, not a full-screen app: no maximize, and no wider
        // than the pages' content, so a big monitor never shows a strip of
        // empty background. It opens where it was left.
        if (AppWindow.Presenter is OverlappedPresenter presenter)
            presenter.IsMaximizable = false;
        ApplySizeLimits();
        RestorePlacement();
        // The limits are in physical pixels: redo them when the window moves
        // to a monitor with another scaling.
        AppWindow.Changed += (_, args) =>
        {
            if (args.DidPositionChange || args.DidSizeChange)
                ApplySizeLimits();
        };

        Nav.Loaded += (_, _) =>
        {
            if (Nav.SettingsItem is NavigationViewItem settings)
                settings.Content = Loc.Get("nav.settings");
        };
        ContentFrame.Navigate(typeof(DashboardPage));
        Activated += CheckForUpdateOnce;

        // The status card under the menu.
        MetricsHistory.Start(DispatcherQueue);
        MetricsHistory.Updated += RefreshStatus;
        _serviceTimer = DispatcherQueue.CreateTimer();
        _serviceTimer.Interval = TimeSpan.FromSeconds(5);
        _serviceTimer.Tick += (_, _) => RefreshService();
        _serviceTimer.Start();
        RefreshService();
        RefreshStatus();
        Closed += (_, _) =>
        {
            SavePlacement();
            _serviceTimer.Stop();
            MetricsHistory.Updated -= RefreshStatus;
        };
    }

    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _serviceTimer;

    // In effective pixels (DIPs): the pages' 1100 px column with its padding,
    // the 232 px menu and the window frame.
    private const int MinWidthDip = 760, MinHeightDip = 520, MaxWidthDip = 1420;
    private const int DefaultWidthDip = 1280, DefaultHeightDip = 820;
    private double _limitsScale;

    private double Scale()
    {
        uint dpi = GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this));
        return dpi > 0 ? dpi / 96.0 : 1.0;
    }

    private void ApplySizeLimits()
    {
        double scale = Scale();
        if (scale == _limitsScale || AppWindow.Presenter is not OverlappedPresenter presenter)
            return;
        _limitsScale = scale;
        presenter.PreferredMinimumWidth = (int)(MinWidthDip * scale);
        presenter.PreferredMinimumHeight = (int)(MinHeightDip * scale);
        presenter.PreferredMaximumWidth = (int)(MaxWidthDip * scale);
    }

    // Back where it was, if that spot is still on a screen (a monitor may
    // have been unplugged); else the default size.
    private void RestorePlacement()
    {
        var s = AppSettings.Current;
        if (s.WindowX is int x && s.WindowY is int y && s.WindowWidth is int w && s.WindowHeight is int h && w > 0 && h > 0)
        {
            var rect = new Windows.Graphics.RectInt32(x, y, w, h);
            var area = DisplayArea.GetFromRect(rect, DisplayAreaFallback.None);
            if (area is not null)
            {
                var work = area.WorkArea;
                bool visible = x + w > work.X + 40 && x < work.X + work.Width - 40 && y >= work.Y - 8 && y < work.Y + work.Height - 40;
                if (visible)
                {
                    AppWindow.MoveAndResize(rect);
                    return;
                }
            }
        }
        double scale = Scale();
        AppWindow.Resize(new Windows.Graphics.SizeInt32((int)(DefaultWidthDip * scale), (int)(DefaultHeightDip * scale)));
    }

    private void SavePlacement()
    {
        // Minimized, the position is off screen: keep the last good one.
        if (AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized })
            return;
        try
        {
            // Other parts of the app save settings too: start from the file.
            AppSettings.Load();
            var s = AppSettings.Current;
            s.WindowX = AppWindow.Position.X;
            s.WindowY = AppWindow.Position.Y;
            s.WindowWidth = AppWindow.Size.Width;
            s.WindowHeight = AppWindow.Size.Height;
            AppSettings.Save();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Warn($"saving the window placement failed: {e.Message}");
        }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    private void RefreshService()
    {
        bool running = Autostart.IsServiceRunning();
        ServiceText.Text = Loc.Get(running ? "nav.status.running" : "nav.status.stopped");
        ServiceDot.Fill = (Brush)Application.Current.Resources[running ? "RedlineGoodBrush" : "RedlineWarnBrush"];
    }

    // GPU from the driver once a second; CPU from the frame time helper,
    // when the advanced measurements are on.
    private void RefreshStatus()
    {
        if (MetricsHistory.Latest is { } m)
        {
            var parts = new List<string>();
            if (m.Valid.HasFlag(Native.RedlineNative.MetricFlags.Temp))
                parts.Add($"{m.TempC:0} °C");
            if (m.Valid.HasFlag(Native.RedlineNative.MetricFlags.Power))
                parts.Add($"{m.BoardPowerW:0} W");
            GpuStatusText.Text = parts.Count > 0 ? string.Join(" · ", parts) : "—";
        }
        var cpu = new List<string>();
        if (FrametimeHelper.CpuTemperature() is { } t)
            cpu.Add($"{t:0} °C");
        if (FrametimeHelper.CpuPower() is { } w)
            cpu.Add($"{w:0} W");
        CpuStatusText.Text = cpu.Count > 0 ? string.Join(" · ", cpu) : "—";
    }

    // Once per launch look for a new release, if the daily check is due
    // (it stays due while an update waits). A failure only goes to the log.
    private bool _updateChecked;

    private async void CheckForUpdateOnce(object sender, WindowActivatedEventArgs args)
    {
        if (_updateChecked)
            return;
        _updateChecked = true;
        if (!Updater.AutoCheckDue)
            return;
        try
        {
            if (await Updater.CheckNowAsync() is { } update)
            {
                UpdateBar.Message = Loc.Format("settings.updates.available", update.Name);
                UpdateBar.IsOpen = true;
            }
        }
        catch (Exception e) when (e is System.Net.Http.HttpRequestException or TaskCanceledException
                                      or System.Text.Json.JsonException or KeyNotFoundException or InvalidOperationException)
        {
            Log.Warn($"update check failed: {e.Message}");
        }
    }

    private void UpdateBarView_Click(object sender, RoutedEventArgs e)
    {
        UpdateBar.IsOpen = false;
        Nav.SelectedItem = Nav.SettingsItem;
    }

    // Opens a page by its menu item's Tag ("graphics", "tuning", ...), as if
    // the user had clicked it, so the menu shows where they are.
    public void NavigateTo(string tag)
    {
        foreach (var item in Nav.MenuItems)
        {
            if (item is NavigationViewItem nvi && nvi.Tag as string == tag)
            {
                Nav.SelectedItem = nvi;
                return;
            }
        }
    }

    private void Nav_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        Type page = args.IsSettingsSelected
            ? typeof(SettingsPage)
            : (args.SelectedItemContainer?.Tag as string) switch
            {
                "graphics" => typeof(GraphicsPage),
                "display" => typeof(DisplayPage),
                "tuning" => typeof(TuningPage),
                "overlay" => typeof(OverlayPage),
                _ => typeof(DashboardPage),
            };
        if (ContentFrame.CurrentSourcePageType != page)
            ContentFrame.Navigate(page, null, new EntranceNavigationTransitionInfo());
    }
}
