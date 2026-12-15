using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using Redline.Localization;
using Redline.Services;

namespace Redline.Pages;

// Settings for the in-game overlay. The tray service draws it and reads
// these values from settings.json about once a second, so every change
// here is saved right away and shows up on screen without an Apply.
public sealed partial class OverlayPage : Page
{
    // The service's metric names (overlay.cpp), in the groups and colors
    // of the horizontal line: game, GPU, CPU, system. Game, CPU and system
    // go in the left column, the longer GPU group in the right one.
    private static readonly (string Title, Windows.UI.Color Color, bool Left, string[] Names)[] MetricGroups =
    [
        ("overlay.group.game", Windows.UI.Color.FromArgb(255, 0xE0, 0x31, 0x2F), true, ["fps", "frametime"]),
        ("overlay.group.gpu", Windows.UI.Color.FromArgb(255, 0x3F, 0xA3, 0x4D), false,
         ["gpu_usage", "gpu_temp", "gpu_hotspot", "gpu_clock", "gpu_power", "vram", "fan"]),
        ("overlay.group.cpu", Windows.UI.Color.FromArgb(255, 0xC9, 0x8A, 0x00), true, ["cpu_usage", "cpu_temp", "cpu_power"]),
        ("overlay.group.system", Windows.UI.Color.FromArgb(255, 0xB4, 0x55, 0xC8), true, ["ram"]),
    ];

    private static readonly string[] Positions = ["top_left", "top_center", "top_right", "bottom_left", "bottom_right"];

    private static readonly string[] Modes = ["off", "games", "always"];

    private static readonly string[] Layouts = ["vertical", "horizontal"];

    private readonly List<(string Name, CheckBox Box)> _checks = [];
    private bool _loading;

    public OverlayPage()
    {
        InitializeComponent();
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(ModeBar, Loc.Get("overlay.mode"));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(LayoutBox, Loc.Get("overlay.layout"));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(PositionBox, Loc.Get("overlay.position"));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(ScaleSlider, Loc.Get("overlay.size"));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(OpacitySlider, Loc.Get("overlay.opacity"));
    }

    private RadioButton[] ModeButtons => [ModeOff, ModeGames, ModeAlways];

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        _loading = true;
        var settings = AppSettings.Current;
        string mode = settings.OverlayMode ?? (settings.OverlayEnabled ? "games" : "off");
        ModeButtons[Math.Max(Array.IndexOf(Modes, mode), 0)].IsChecked = true;
        UpdateModeHint();

        PositionBox.Items.Clear();
        foreach (var p in Positions)
            PositionBox.Items.Add(Loc.Get($"overlay.position.{p}"));
        PositionBox.SelectedIndex = Math.Max(Array.IndexOf(Positions, settings.OverlayPosition), 0);

        LayoutBox.Items.Clear();
        foreach (var l in Layouts)
            LayoutBox.Items.Add(Loc.Get($"overlay.layout.{l}"));
        LayoutBox.SelectedIndex = Math.Max(Array.IndexOf(Layouts, settings.OverlayLayout), 0);
        ScaleSlider.Value = Math.Clamp(settings.OverlayScale, (int)ScaleSlider.Minimum, (int)ScaleSlider.Maximum);
        OpacitySlider.Value = Math.Clamp(settings.OverlayOpacity, (int)OpacitySlider.Minimum, (int)OpacitySlider.Maximum);
        UpdateSliderValues();

        var chosen = settings.OverlayMetrics.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        _checks.Clear();
        MetricsLeft.Children.Clear();
        MetricsRight.Children.Clear();
        foreach (var (title, color, left, names) in MetricGroups)
        {
            var group = new StackPanel { Spacing = 0 };
            group.Children.Add(new TextBlock
            {
                Text = Loc.Get(title),
                Foreground = new SolidColorBrush(color),
                Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"],
            });
            foreach (string name in names)
            {
                var box = new CheckBox { Content = Loc.Get($"overlay.metric.{name}"), IsChecked = chosen.Contains(name) };
                box.Checked += Metric_Changed;
                box.Unchecked += Metric_Changed;
                _checks.Add((name, box));
                group.Children.Add(box);
            }
            (left ? MetricsLeft : MetricsRight).Children.Add(group);
        }
        UpdateFrametime();
        _loading = false;
    }

    // --- Frame time helper ----------------------------------------------

    private void UpdateFrametime()
    {
        bool enabled = AppSettings.Current.FrametimeEnabled;
        bool running = FrametimeHelper.IsRunning();
        FrametimeButton.Content = Loc.Get(enabled ? "overlay.frametime.disable" : "overlay.frametime.enable");
        SetPill(FrametimePill, FrametimePillText, running, Loc.Get(running ? "overlay.frametime.on"
            : enabled ? "overlay.frametime.not_running"
            : "overlay.frametime.off"));
        // On but not running needs a word on how to get it back.
        SetNote(FrametimeStatus, enabled && !running ? Loc.Get("overlay.frametime.stopped") : null);
        UpdateCpuTemp(running);
    }

    // A green pill for what works now, an amber one for what doesn't.
    private static void SetPill(Border pill, TextBlock text, bool good, string label)
    {
        var resources = Application.Current.Resources;
        pill.Style = (Style)resources[good ? "PillGoodBorderStyle" : "PillWarnBorderStyle"];
        text.Foreground = (Brush)resources[good ? "RedlineGoodTextBrush" : "RedlineWarnTextBrush"];
        text.Text = label;
    }

    private static void SetNote(TextBlock note, string? text)
    {
        note.Text = text ?? "";
        note.Visibility = text is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void UpdateCpuTemp(bool helperRunning)
    {
        bool installed = FrametimeHelper.IsPawnIoInstalled();
        PawnIoButton.Visibility = installed || !FrametimeHelper.CanInstallPawnIo ? Visibility.Collapsed : Visibility.Visible;
        if (FrametimeHelper.CpuTemperature() is { } celsius)
        {
            SetPill(CpuTempPill, CpuTempPillText, true, Loc.Format("overlay.cputemp.reading", Math.Round(celsius).ToString("0")));
            SetNote(CpuTempStatus, null);
        }
        else if (!installed)
        {
            SetPill(CpuTempPill, CpuTempPillText, false, Loc.Get("overlay.cputemp.not_installed"));
            SetNote(CpuTempStatus, null);
        }
        else
        {
            SetPill(CpuTempPill, CpuTempPillText, false, Loc.Get("overlay.cputemp.installed"));
            SetNote(CpuTempStatus, Loc.Get(helperRunning ? "overlay.cputemp.waiting" : "overlay.cputemp.needs_helper"));
        }
    }

    private async void PawnIoButton_Click(object sender, RoutedEventArgs e)
    {
        PawnIoButton.IsEnabled = false;
        try
        {
            if (!await FrametimeHelper.InstallPawnIoAsync())
            {
                SetNote(CpuTempStatus, Loc.Get("overlay.cputemp.install_failed"));
                return;
            }
            UpdateCpuTemp(FrametimeHelper.IsRunning());
        }
        finally
        {
            PawnIoButton.IsEnabled = true;
        }
    }

    private async void FrametimeButton_Click(object sender, RoutedEventArgs e)
    {
        FrametimeButton.IsEnabled = false;
        try
        {
            if (AppSettings.Current.FrametimeEnabled)
            {
                if (await FrametimeHelper.DisableAsync())
                {
                    AppSettings.Current.FrametimeEnabled = false;
                    AppSettings.Save();
                }
            }
            else if (await FrametimeHelper.EnableAsync())
            {
                AppSettings.Current.FrametimeEnabled = true;
                AppSettings.Save();
                // The helper takes a moment to start its trace.
                await Task.Delay(1500);
            }
            else
            {
                SetNote(FrametimeStatus, Loc.Get("overlay.frametime.failed"));
                return;
            }
            UpdateFrametime();
        }
        finally
        {
            FrametimeButton.IsEnabled = true;
        }
    }

    private void Mode_Checked(object sender, RoutedEventArgs e)
    {
        int index = sender is RadioButton button ? Array.IndexOf(ModeButtons, button) : -1;
        if (index < 0)
            return;
        UpdateModeHint();
        if (_loading)
            return;
        string mode = Modes[index];
        AppSettings.Current.OverlayMode = mode;
        AppSettings.Current.OverlayEnabled = mode != "off"; // what older services read
        AppSettings.Save();
    }

    private void UpdateModeHint()
    {
        int index = Array.FindIndex(ModeButtons, b => b.IsChecked == true);
        string mode = Modes[Math.Max(index, 0)];
        ModeHint.Text = Loc.Get($"overlay.mode.{mode}.desc");
    }

    private void PositionBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || PositionBox.SelectedIndex < 0)
            return;
        AppSettings.Current.OverlayPosition = Positions[PositionBox.SelectedIndex];
        AppSettings.Save();
    }

    private void LayoutBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || LayoutBox.SelectedIndex < 0)
            return;
        AppSettings.Current.OverlayLayout = Layouts[LayoutBox.SelectedIndex];
        AppSettings.Save();
    }

    private void ScaleSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        UpdateSliderValues();
        if (_loading)
            return;
        AppSettings.Current.OverlayScale = (int)ScaleSlider.Value;
        AppSettings.Save();
    }

    private void OpacitySlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        UpdateSliderValues();
        if (_loading)
            return;
        AppSettings.Current.OverlayOpacity = (int)OpacitySlider.Value;
        AppSettings.Save();
    }

    private void UpdateSliderValues()
    {
        // The sliders' Value in XAML can raise this before the other exists.
        if (ScaleSlider is null || OpacitySlider is null || ScaleValue is null || OpacityValue is null)
            return;
        ScaleValue.Text = $"{(int)ScaleSlider.Value}%";
        OpacityValue.Text = $"{(int)OpacitySlider.Value}%";
    }

    private void Metric_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading)
            return;
        AppSettings.Current.OverlayMetrics = string.Join(',', _checks.Where(c => c.Box.IsChecked == true).Select(c => c.Name));
        AppSettings.Save();
    }
}
