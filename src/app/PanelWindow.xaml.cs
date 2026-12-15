using System.Runtime.InteropServices;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using Redline.Localization;
using Redline.Services;
using static Redline.Native.RedlineNative;

namespace Redline;

// The quick panel. The service starts Redline.exe --panel at the first
// Ctrl+Alt+R; this process then stays in the background with the panel
// hidden, and the service shows or hides it through a named event, so from
// the second time on it opens at once. After ten minutes hidden it exits to
// give the memory back.
//
// It is an ordinary window over the game, not drawn into it: no injection,
// so nothing for anti-cheat to see. The game loses focus while it is open
// (some games pause), and over exclusive fullscreen Windows minimizes the
// game instead.
public sealed partial class PanelWindow : Window
{
    public const string ToggleEventName = @"Local\RedlinePanelToggle";
    private const double WidthDip = 360;
    private static readonly TimeSpan IdleExit = TimeSpan.FromMinutes(10);
    // Activation settles for a moment after showing; losing focus before
    // that is not the user clicking away.
    private static readonly TimeSpan DeactivateGrace = TimeSpan.FromMilliseconds(600);

    // Restart: what toggling it with the game open needs before it shows.
    private enum Restart { None, Needed, Maybe }

    private sealed record GraphicsItem(Feature Feature, string Key, Param? Param = null, bool Numeric = false,
                                       Restart Restart = Restart.None);

    // The settings people change in a game; the rest stay on the Graphics page.
    private static readonly GraphicsItem[] GraphicsItems =
    [
        // The driver swaps the game's FSR 3.1 DLL when the game loads it, so
        // a game already running keeps the one it has until restarted.
        new(Feature.FsrMlUpscaling, "fsr_upscaling", Restart: Restart.Needed),
        new(Feature.FsrMlFrameGen, "fsr_framegen", Restart: Restart.Needed),
        new(Feature.AntiLag, "anti_lag"),
        new(Feature.Chill, "chill"),
        // Seen taking effect only after a restart in some games.
        new(Feature.Frtc, "frtc", Param.FrtcFps, Numeric: true, Restart: Restart.Maybe),
        new(Feature.Afmf, "afmf"),
        new(Feature.ImageSharpening, "sharpening", Param.Sharpness),
    ];

    private sealed class GraphicsRow
    {
        public required GraphicsItem Item;
        public required ToggleSwitch Toggle;
        public required TextBlock Title;
        public required TextBlock Notice;
        public StackPanel? Panel;
        public FrameworkElement? ParamControl;
    }

    private static readonly string[] OverlayModes = ["off", "games", "always"];
    private static readonly string[] OverlayLayouts = ["vertical", "horizontal"];
    private static readonly (string Key, string Label)[] Presets =
    [
        ("balanced", "preset.default_balanced"),
        ("quiet", "preset.quiet"),
        ("power_saver", "preset.power_saver"),
        ("turbo", "preset.turbo"),
        ("rage", "preset.rage"),
    ];
    private static readonly Dictionary<string, Preset> PresetValues = new()
    {
        ["balanced"] = Preset.Balanced,
        ["quiet"] = Preset.Quiet,
        ["power_saver"] = Preset.PowerSaver,
        ["turbo"] = Preset.Turbo,
        ["rage"] = Preset.Rage,
    };

    private readonly EventWaitHandle _toggle;
    private readonly IntPtr _hwnd;
    private readonly DispatcherQueueTimer _metricsTimer;
    private readonly DispatcherQueueTimer _idleTimer;
    private readonly DispatcherQueueTimer _paramTimer;
    private readonly List<GraphicsRow> _graphicsRows = [];
    private readonly List<(Func<string> Read, TextBlock Value)> _metrics = [];
    private readonly HashSet<FrameworkElement> _dirtyParams = [];
    private IntPtr _game;
    private string? _gameExe;
    // The game the restart notices were shown for; they go once it changes.
    private string? _noticeGame;
    private Metrics? _gpuMetrics;
    private FrametimeHelper.FrameStats? _frameStats;
    private DateTime _shownAt;
    private bool _visible;
    private bool _updating;

    public PanelWindow(EventWaitHandle toggle)
    {
        _toggle = toggle;
        InitializeComponent();
        _hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);

        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "redline.ico"));
        AppWindow.IsShownInSwitchers = false;
        var presenter = OverlappedPresenter.Create();
        presenter.SetBorderAndTitleBar(false, false);
        presenter.IsResizable = false;
        presenter.IsMaximizable = false;
        presenter.IsMinimizable = false;
        presenter.IsAlwaysOnTop = true;
        AppWindow.SetPresenter(presenter);
        // Alt+F4 hides it like Esc; the process stays for the next time.
        AppWindow.Closing += (_, e) =>
        {
            e.Cancel = true;
            HidePanel();
        };
        Activated += OnActivated;

        _metricsTimer = DispatcherQueue.CreateTimer();
        _metricsTimer.Interval = TimeSpan.FromSeconds(1);
        _metricsTimer.Tick += (_, _) => RefreshMetrics();
        _idleTimer = DispatcherQueue.CreateTimer();
        _idleTimer.Interval = IdleExit;
        _idleTimer.IsRepeating = false;
        _idleTimer.Tick += (_, _) => ExitPanel();
        _paramTimer = DispatcherQueue.CreateTimer();
        _paramTimer.Interval = TimeSpan.FromMilliseconds(400);
        _paramTimer.IsRepeating = false;
        _paramTimer.Tick += (_, _) => CommitParams();

        BuildMetrics();
        BuildGraphics();
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(CloseButton, Loc.Get("panel.close"));
        foreach (var l in OverlayLayouts)
            OverlayLayoutBox.Items.Add(Loc.Get($"overlay.layout.{l}"));

        // The service's Ctrl+Alt+R, and a second --panel start, set the event.
        var listener = new Thread(() =>
        {
            while (_toggle.WaitOne())
                DispatcherQueue.TryEnqueue(Toggle);
        }) { IsBackground = true, Name = "panel toggle" };
        listener.Start();
    }

    // --- Showing and hiding --------------------------------------------

    private void Toggle()
    {
        if (_visible)
            HidePanel();
        else
            ShowPanel();
    }

    public void ShowPanel()
    {
        IntPtr front = GetForegroundWindow();
        if (front != IntPtr.Zero && front != _hwnd)
            _game = front;
        _gameExe = GameFsr.GameExe(_game);
        GameText.Text = _gameExe is null ? "Redline" : Path.GetFileName(_gameExe);
        if (_gameExe != _noticeGame)
        {
            _noticeGame = null;
            foreach (var row in _graphicsRows)
                row.Notice.Visibility = Visibility.Collapsed;
        }

        // On the right edge of the game's screen: the whole height over a
        // fullscreen game, which hides the taskbar, else above the taskbar.
        IntPtr anchor = _game != IntPtr.Zero ? _game : _hwnd;
        var area = DisplayArea.GetFromWindowId(Win32Interop.GetWindowIdFromWindow(anchor), DisplayAreaFallback.Primary);
        bool fullscreen = _gameExe is not null && CoversScreen(_game, area.OuterBounds);
        RectInt32 bounds = fullscreen ? area.OuterBounds : area.WorkArea;
        // Taking focus from a fullscreen game would bring the taskbar up;
        // marked fullscreen, the panel keeps it down like the game did.
        MarkFullscreen(fullscreen);
        double scale = 1.0;
        IntPtr monitor = MonitorFromWindow(anchor, MonitorDefaultToPrimary);
        if (GetDpiForMonitor(monitor, 0, out uint dpiX, out _) == 0 && dpiX > 0)
            scale = dpiX / 96.0;
        int width = (int)Math.Round(WidthDip * scale);
        AppWindow.MoveAndResize(new RectInt32(bounds.X + bounds.Width - width, bounds.Y, width, bounds.Height));

        RefreshAll();
        _idleTimer.Stop();
        _visible = true;
        _shownAt = DateTime.UtcNow;
        AppWindow.Show(true);
        Activate();
        BringToFront();
        CloseButton.Focus(FocusState.Programmatic);
        _metricsTimer.Start();
        Log.Info($"panel: shown over {GameText.Text}");
    }

    private void HidePanel()
    {
        if (!_visible)
            return;
        _visible = false;
        _metricsTimer.Stop();
        if (_paramTimer.IsRunning)
        {
            _paramTimer.Stop();
            CommitParams();
        }
        AppWindow.Hide();
        // Back to the game, so it gets the keyboard and mouse again.
        if (_game != IntPtr.Zero && IsWindow(_game))
            SetForegroundWindow(_game);
        _idleTimer.Start();
    }

    private void ExitPanel()
    {
        if (_visible)
            return;
        Log.Info("panel: hidden for a while, exiting");
        Gpu.Shutdown();
        Application.Current.Exit();
    }

    private void OnActivated(object sender, WindowActivatedEventArgs args)
    {
        // Clicking back into the game puts the panel away.
        if (args.WindowActivationState == WindowActivationState.Deactivated && _visible &&
            DateTime.UtcNow - _shownAt > DeactivateGrace)
            HidePanel();
    }

    private void Root_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Escape)
        {
            HidePanel();
            e.Handled = true;
        }
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e) => HidePanel();

    // Windows only lets a window come in front of the game when the program
    // in front allows it; joining the game's input queue for a moment is
    // the usual way for a panel opened by a shortcut.
    private void BringToFront()
    {
        IntPtr front = GetForegroundWindow();
        uint frontThread = front != IntPtr.Zero ? GetWindowThreadProcessId(front, out _) : 0;
        uint ownThread = GetCurrentThreadId();
        bool attached = frontThread != 0 && frontThread != ownThread && AttachThreadInput(ownThread, frontThread, true);
        SetForegroundWindow(_hwnd);
        BringWindowToTop(_hwnd);
        if (attached)
            AttachThreadInput(ownThread, frontThread, false);
    }

    private static bool CoversScreen(IntPtr window, RectInt32 screen) =>
        GetWindowRect(window, out Rect r) && r.Left <= screen.X && r.Top <= screen.Y &&
        r.Right >= screen.X + screen.Width && r.Bottom >= screen.Y + screen.Height;

    private ITaskbarList2? _taskbar;
    private bool _markedFullscreen;

    private void MarkFullscreen(bool fullscreen)
    {
        if (fullscreen == _markedFullscreen)
            return;
        try
        {
            if (_taskbar is null)
            {
                _taskbar = (ITaskbarList2)new TaskbarList();
                _taskbar.HrInit();
            }
            _taskbar.MarkFullscreenWindow(_hwnd, fullscreen);
            _markedFullscreen = fullscreen;
        }
        catch (COMException ex)
        {
            Log.Warn($"panel: taskbar: {ex.Message}");
        }
    }

    [ComImport, Guid("56FDF344-FD6D-11d0-958A-006097C9A090"), ClassInterface(ClassInterfaceType.None)]
    private class TaskbarList { }

    [ComImport, Guid("602D4995-B13A-429b-A66E-1935E44F4317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ITaskbarList2
    {
        void HrInit();
        void AddTab(IntPtr hwnd);
        void DeleteTab(IntPtr hwnd);
        void ActivateTab(IntPtr hwnd);
        void SetActiveAlt(IntPtr hwnd);
        void MarkFullscreenWindow(IntPtr hwnd, [MarshalAs(UnmanagedType.Bool)] bool fullscreen);
    }

    // --- Metrics -------------------------------------------------------

    private void BuildMetrics()
    {
        string dash = "—";
        // One driver read per refresh (RefreshMetrics), shared by the GPU tiles.
        string? Gpu1(Func<Metrics, string> read, MetricFlags flag) =>
            _gpuMetrics is { } m && m.Valid.HasFlag(flag) ? read(m) : null;
        // Two readings in one tile, one per line (the tiles are narrow), with
        // what is missing left out.
        string Pair(string? a, string? b) =>
            a is not null && b is not null ? $"{a}\n{b}" : a ?? b ?? dash;

        // The helper's frame times first: with the panel in front, the
        // driver's frame rate is the panel's, not the game's.
        AddMetric(Loc.Get("overlay.metric.fps"), true, () => FrametimeHelper.Fps() is { } measured ? $"{measured:0}"
                                                         : Gpu.Fps() is { } fps ? fps.ToString() : dash);
        AddMetric(Loc.Get("panel.metric.low1"), true, () => _frameStats is { } f && f.Low1Fps > 0 ? $"{f.Low1Fps:0}" : dash);
        AddMetric(Loc.Get("panel.metric.frametime"), true, () => _frameStats is { } f ? $"{f.AverageMs:0.0} ms" : dash);
        AddMetric("GPU", false, () => Pair(Gpu1(m => $"{m.TempC:0} °C", MetricFlags.Temp),
                                           Gpu1(m => $"{m.BoardPowerW:0} W", MetricFlags.Power)));
        AddMetric("Hotspot", false, () => Gpu1(m => $"{m.HotspotC:0} °C", MetricFlags.Hotspot) ?? dash);
        AddMetric("CPU", false, () => Pair(FrametimeHelper.CpuTemperature() is { } c ? $"{c:0} °C" : null,
                                           FrametimeHelper.CpuPower() is { } w ? $"{w:0} W" : null));
    }

    // A tile in the 3-column grid: the frame numbers big on the first row,
    // the rest smaller below.
    private void AddMetric(string label, bool big, Func<string> read)
    {
        int index = _metrics.Count;
        int row = index / 3;
        if (MetricsGrid.RowDefinitions.Count <= row)
            MetricsGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var resources = Application.Current.Resources;
        var labelText = new TextBlock
        {
            Text = label,
            FontSize = 11,
            Foreground = (Brush)resources["RedlineTextSecondaryBrush"],
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        var value = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap };
        if (big)
        {
            value.Style = (Style)resources["MediumNumberStyle"];
        }
        else
        {
            value.FontSize = 15;
            value.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
            value.Foreground = (Brush)resources["RedlineTextBrush"];
        }
        var stack = new StackPanel { Spacing = 2 };
        stack.Children.Add(labelText);
        stack.Children.Add(value);
        var tile = new Border
        {
            Background = (Brush)resources["RedlineCardBrush"],
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(12, 10, 12, 10),
            Child = stack,
        };
        Grid.SetRow(tile, row);
        Grid.SetColumn(tile, index % 3);
        MetricsGrid.Children.Add(tile);
        _metrics.Add((read, value));
    }

    private void RefreshMetrics()
    {
        // The game was closed with the panel open: nothing left to sit over.
        if (_game != IntPtr.Zero && !IsWindow(_game))
        {
            Log.Info("panel: game closed, hiding");
            HidePanel();
            return;
        }
        _gpuMetrics = Gpu.ReadMetrics();
        _frameStats = FrametimeHelper.ReadFrameStats();
        foreach (var (read, value) in _metrics)
            value.Text = read();
    }

    // --- Graphics ------------------------------------------------------

    private void BuildGraphics()
    {
        foreach (var item in GraphicsItems)
        {
            var title = new TextBlock
            {
                Text = Loc.Get($"graphics.{item.Key}"),
                VerticalAlignment = VerticalAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
            };
            var toggle = new ToggleSwitch { OnContent = "", OffContent = "", MinWidth = 0, VerticalAlignment = VerticalAlignment.Center };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(toggle, title.Text);
            var header = new Grid { ColumnSpacing = 8, MinHeight = 40 };
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(toggle, 1);
            header.Children.Add(title);
            header.Children.Add(toggle);

            var notice = new TextBlock
            {
                Text = Loc.Get(item.Restart == Restart.Needed ? "panel.restart" : "panel.restart_maybe"),
                Style = (Style)Application.Current.Resources["CautionCaptionStyle"],
                TextWrapping = TextWrapping.Wrap,
                Visibility = Visibility.Collapsed,
            };
            var row = new GraphicsRow { Item = item, Toggle = toggle, Title = title, Notice = notice };
            var panel = new StackPanel { Spacing = 2 };
            row.Panel = panel;
            panel.Children.Add(header);
            panel.Children.Add(notice);
            if (item.Param is { } param)
            {
                if (item.Numeric)
                {
                    var box = new NumberBox
                    {
                        Header = Loc.Get("graphics.param.target") + " (FPS)",
                        Tag = param,
                        SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline,
                        ValidationMode = NumberBoxValidationMode.InvalidInputOverwritten,
                    };
                    box.ValueChanged += (b, _) => ParamChanged(b);
                    row.ParamControl = box;
                }
                else
                {
                    var slider = new Slider { Header = Loc.Get("graphics.param.sharpness"), Tag = param };
                    slider.ValueChanged += (s, _) => ParamChanged((Slider)s);
                    row.ParamControl = slider;
                }
                row.ParamControl.Visibility = Visibility.Collapsed;
                panel.Children.Add(row.ParamControl);
            }
            toggle.Toggled += (_, _) => OnGraphicsToggled(row);
            _graphicsRows.Add(row);
            GraphicsPanel.Children.Add(panel);
        }
    }

    private void RefreshFsrStatus()
    {
        // Only when there is a game in front and this GPU can upgrade FSR.
        if (_gameExe is null || !Gpu.GetFeature(Feature.FsrMlUpscaling).Supported)
        {
            FsrGameStatusBox.Visibility = Visibility.Collapsed;
            return;
        }
        GameFsrInfo fsr = GameFsr.Detect(_gameExe);
        FsrGameStatus.Text = Loc.Get(fsr.Upscaler && fsr.FrameGen ? "panel.fsr.both"
                                     : fsr.Upscaler ? "panel.fsr.upscaling"
                                     : "panel.fsr.none");
        FsrGameStatusBox.Visibility = Visibility.Visible;
    }

    private void RefreshGraphics()
    {
        foreach (var row in _graphicsRows)
        {
            FeatureState state = Gpu.GetFeature(row.Item.Feature);
            row.Toggle.IsEnabled = state.Supported;
            row.Toggle.IsOn = state.Enabled;
            // Same as the Graphics page: what isn't supported isn't listed.
            bool hidden = !state.Supported && state.Status is RL_OK or RL_E_NOT_SUPPORTED;
            if (row.Panel is not null)
                row.Panel.Visibility = hidden ? Visibility.Collapsed : Visibility.Visible;
            row.Title.Opacity = state.Supported ? 1.0 : 0.5;
            if (row.ParamControl is null)
                continue;
            var value = state.Supported && state.Enabled && row.Item.Param is { } p ? Gpu.GetParam(p) : null;
            bool show = value is { } got && got.Range.IsValid;
            row.ParamControl.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            if (!show)
                continue;
            var (range, current) = value!.Value;
            double v = Math.Clamp(current, range.Min, range.Max);
            switch (row.ParamControl)
            {
                case NumberBox box:
                    box.Minimum = range.Min;
                    box.Maximum = range.Max;
                    box.SmallChange = range.Step;
                    box.Value = v;
                    break;
                case Slider slider:
                    slider.Minimum = range.Min;
                    slider.Maximum = range.Max;
                    slider.StepFrequency = range.Step;
                    slider.Value = v;
                    slider.Header = $"{Loc.Get("graphics.param.sharpness")}: {(int)v}%";
                    break;
            }
        }
    }

    private void OnGraphicsToggled(GraphicsRow row)
    {
        if (_updating)
            return;
        bool before = Gpu.GetFeature(row.Item.Feature).Enabled;
        try
        {
            Gpu.SetFeature(row.Item.Feature, row.Toggle.IsOn);
        }
        catch (RedlineException ex)
        {
            Log.Warn($"panel: {row.Item.Key}: {ex.Message}");
        }
        // Changed with a game open: say when it needs a restart. Read back
        // from the driver, which can refuse or switch something else too.
        if (row.Item.Restart != Restart.None && _gameExe is not null &&
            Gpu.GetFeature(row.Item.Feature).Enabled != before)
        {
            row.Notice.Visibility = Visibility.Visible;
            _noticeGame = _gameExe;
        }
        // Some features turn others off (Chill and Anti-Lag do not mix).
        _updating = true;
        try
        {
            RefreshGraphics();
        }
        finally
        {
            _updating = false;
        }
    }

    private void ParamChanged(FrameworkElement control)
    {
        if (control is Slider s)
            s.Header = $"{Loc.Get("graphics.param.sharpness")}: {(int)s.Value}%";
        if (_updating)
            return;
        _dirtyParams.Add(control);
        _paramTimer.Stop();
        _paramTimer.Start();
    }

    private void CommitParams()
    {
        foreach (var control in _dirtyParams)
        {
            (Param? param, double value) = control switch
            {
                Slider s => (s.Tag as Param?, s.Value),
                NumberBox b => (b.Tag as Param?, b.Value),
                _ => (null, double.NaN),
            };
            if (param is null || double.IsNaN(value))
                continue;
            try
            {
                Gpu.SetParam(param.Value, (int)Math.Round(value));
            }
            catch (RedlineException ex)
            {
                Log.Warn($"panel: {param}: {ex.Message}");
            }
        }
        _dirtyParams.Clear();
    }

    // --- Overlay -------------------------------------------------------

    private void RefreshOverlay()
    {
        var settings = AppSettings.Current;
        string mode = settings.OverlayMode ?? (settings.OverlayEnabled ? "games" : "off");
        int modeIndex = Math.Max(Array.IndexOf(OverlayModes, mode), 0);
        OverlayModeOff.IsChecked = modeIndex == 0;
        OverlayModeGames.IsChecked = modeIndex == 1;
        OverlayModeAlways.IsChecked = modeIndex == 2;
        OverlayLayoutBox.SelectedIndex = Math.Max(Array.IndexOf(OverlayLayouts, settings.OverlayLayout), 0);
        OverlayScaleSlider.Value = Math.Clamp(settings.OverlayScale, (int)OverlayScaleSlider.Minimum, (int)OverlayScaleSlider.Maximum);
        UpdateScaleHeader();
    }

    private void OverlayMode_Checked(object sender, RoutedEventArgs e)
    {
        if (_updating || sender is not RadioButton { Tag: string mode } || Array.IndexOf(OverlayModes, mode) < 0)
            return;
        AppSettings.Current.OverlayMode = mode;
        AppSettings.Current.OverlayEnabled = AppSettings.Current.OverlayMode != "off";
        AppSettings.Save();
    }

    private void OverlayLayoutBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_updating || OverlayLayoutBox.SelectedIndex < 0)
            return;
        AppSettings.Current.OverlayLayout = OverlayLayouts[OverlayLayoutBox.SelectedIndex];
        AppSettings.Save();
    }

    private void OverlayScaleSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        UpdateScaleHeader();
        if (_updating)
            return;
        AppSettings.Current.OverlayScale = (int)OverlayScaleSlider.Value;
        AppSettings.Save();
    }

    private void UpdateScaleHeader()
    {
        // The slider's Value in XAML can raise this before it is assigned.
        if (OverlayScaleSlider is null)
            return;
        OverlayScaleSlider.Header = $"{Loc.Get("overlay.size")}: {(int)OverlayScaleSlider.Value}%";
    }

    // --- GPU profile ---------------------------------------------------

    private void RefreshProfile()
    {
        ProfileGrid.Children.Clear();
        ProfileGrid.RowDefinitions.Clear();
        var entries = new List<(string Key, string Label)>();
        if (ProfileStore.LoadCustom() is not null)
            entries.Add(("custom", Loc.Get("panel.gpu.custom")));
        foreach (var (key, label) in Presets)
        {
            if (Gpu.IsPresetSupported(PresetValues[key]))
                entries.Add((key, Loc.Get(label)));
        }
        var profile = ProfileStore.Load();
        string? selected = ProfileStore.IsCustom(profile) ? "custom" : profile?.Tuning.Preset;
        var style = (Style)Application.Current.Resources["TileRadioButtonStyle"];
        // Rows without a lone tile at the end: 2 per row for 2 or 4 profiles,
        // else 3, which also gives long names like "Padrão (Equilibrado)" room.
        int perRow = entries.Count % 3 == 1 || entries.Count == 2 ? 2 : 3;
        ProfileGrid.ColumnDefinitions.Clear();
        for (int c = 0; c < perRow; c++)
            ProfileGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (int i = 0; i < entries.Count; i++)
        {
            var (key, label) = entries[i];
            if (i % perRow == 0)
                ProfileGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var button = new RadioButton
            {
                Content = label,
                Tag = key,
                GroupName = "PanelProfile",
                Style = style,
                IsChecked = key == selected,
            };
            button.Checked += ProfileButton_Checked;
            Grid.SetRow(button, i / perRow);
            Grid.SetColumn(button, i % perRow);
            ProfileGrid.Children.Add(button);
        }
        ProfileStatus.Visibility = Visibility.Collapsed;
    }

    private void ProfileButton_Checked(object sender, RoutedEventArgs e)
    {
        if (_updating || sender is not RadioButton { Tag: string key })
            return;
        try
        {
            if (key == "custom")
                ProfileStore.SwitchToCustom();
            else
                ProfileStore.SwitchToPreset(key);
            Gpu.ApplyProfile(ProfileStore.ProfilePath);
            Log.Info($"panel: profile {key} applied");
            ShowProfileStatus(Loc.Get("panel.gpu.applied"));
        }
        catch (Exception ex) when (ex is RedlineException or IOException or UnauthorizedAccessException)
        {
            Log.Warn($"panel: applying {key} failed: {ex.Message}");
            ShowProfileStatus(Loc.Get("panel.gpu.failed"));
        }
    }

    private void ShowProfileStatus(string text)
    {
        ProfileStatus.Text = text;
        ProfileStatus.Visibility = Visibility.Visible;
    }

    // --- Footer --------------------------------------------------------

    private void RefreshFooter() =>
        ShortcutText.Text = Loc.Format("panel.shortcut",
            global::Redline.Controls.ShortcutsCard.HotkeyName(AppSettings.Current.PanelHotkeyKey));

    // The full app, in its own process; the panel goes away.
    private void OpenAppButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                Path.Combine(AppContext.BaseDirectory, "Redline.exe")) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException)
        {
            Log.Warn($"panel: opening Redline failed: {ex.Message}");
        }
        HidePanel();
    }

    // --- All of it -----------------------------------------------------

    private void RefreshAll()
    {
        // The app or the service may have changed settings since last time.
        AppSettings.Load();
        _updating = true;
        try
        {
            bool ready = Gpu.IsReady;
            GraphicsPanel.Opacity = ready ? 1.0 : 0.4;
            GraphicsPanel.IsHitTestVisible = ready;
            if (ready)
            {
                RefreshFsrStatus();
                RefreshGraphics();
                RefreshProfile();
            }
            else
            {
                FsrGameStatusBox.Visibility = Visibility.Collapsed;
                foreach (var child in ProfileGrid.Children)
                {
                    if (child is Control control)
                        control.IsEnabled = false;
                }
            }
            RefreshOverlay();
            RefreshFooter();
            RefreshMetrics();
        }
        finally
        {
            _updating = false;
        }
    }

    // --- Win32 ---------------------------------------------------------

    private const uint MonitorDefaultToPrimary = 1;

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left, Top, Right, Bottom;
    }

    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetWindowRect(IntPtr hwnd, out Rect rect);

    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool BringWindowToTop(IntPtr hwnd);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool AttachThreadInput(uint attach, uint to, [MarshalAs(UnmanagedType.Bool)] bool doAttach);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("shcore.dll")] private static extern int GetDpiForMonitor(IntPtr monitor, int type, out uint dpiX, out uint dpiY);
}
