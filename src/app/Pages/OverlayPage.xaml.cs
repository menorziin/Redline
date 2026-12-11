using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using Redline.Localization;
using Redline.Services;

namespace Redline.Pages;

// Settings for the in-game overlay. The tray service draws it and reads
// these values from settings.json about once a second, so every change
// here is saved right away and shows up on screen without an Apply.
public sealed partial class OverlayPage : Page
{
    // Same names and order as the service (overlay.cpp).
    private static readonly string[] Metrics =
        ["fps", "gpu_usage", "gpu_temp", "gpu_hotspot", "gpu_power", "gpu_clock", "vram", "cpu_usage", "ram", "fan"];

    private static readonly string[] Positions = ["top_left", "top_right", "bottom_left", "bottom_right"];

    private readonly List<(string Name, CheckBox Box)> _checks = [];
    private bool _loading;

    public OverlayPage()
    {
        InitializeComponent();
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        _loading = true;
        var settings = AppSettings.Current;
        EnabledSwitch.IsOn = settings.OverlayEnabled;

        PositionBox.Items.Clear();
        foreach (var p in Positions)
            PositionBox.Items.Add(Loc.Get($"overlay.position.{p}"));
        PositionBox.SelectedIndex = Math.Max(Array.IndexOf(Positions, settings.OverlayPosition), 0);

        var chosen = settings.OverlayMetrics.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        _checks.Clear();
        MetricsLeft.Children.Clear();
        MetricsRight.Children.Clear();
        for (int i = 0; i < Metrics.Length; i++)
        {
            var box = new CheckBox
            {
                Content = Loc.Get($"overlay.metric.{Metrics[i]}"),
                IsChecked = chosen.Contains(Metrics[i]),
            };
            box.Checked += Metric_Changed;
            box.Unchecked += Metric_Changed;
            _checks.Add((Metrics[i], box));
            // Two columns, filled top to bottom.
            (i < (Metrics.Length + 1) / 2 ? MetricsLeft : MetricsRight).Children.Add(box);
        }
        _loading = false;
    }

    private void EnabledSwitch_Toggled(object sender, RoutedEventArgs e)
    {
        if (_loading)
            return;
        AppSettings.Current.OverlayEnabled = EnabledSwitch.IsOn;
        AppSettings.Save();
    }

    private void PositionBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || PositionBox.SelectedIndex < 0)
            return;
        AppSettings.Current.OverlayPosition = Positions[PositionBox.SelectedIndex];
        AppSettings.Save();
    }

    private void Metric_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading)
            return;
        AppSettings.Current.OverlayMetrics = string.Join(',', _checks.Where(c => c.Box.IsChecked == true).Select(c => c.Name));
        AppSettings.Save();
    }
}
