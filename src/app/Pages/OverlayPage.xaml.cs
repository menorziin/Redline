using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Navigation;
using Windows.System;
using Windows.UI.Core;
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

    private const int ModAlt = 1, ModControl = 2, ModShift = 4, ModWin = 8;

    private readonly List<(string Name, CheckBox Box)> _checks = [];
    private bool _loading;
    private bool _capturing;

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
        _capturing = false;
        UpdateHotkeyButton();
        HotkeyBar.IsOpen = false;
        _loading = false;
    }

    // --- Hotkey ---------------------------------------------------------

    public static string HotkeyName(int mods, int key)
    {
        var parts = new List<string>();
        if ((mods & ModControl) != 0) parts.Add("Ctrl");
        if ((mods & ModAlt) != 0) parts.Add("Alt");
        if ((mods & ModShift) != 0) parts.Add("Shift");
        if ((mods & ModWin) != 0) parts.Add("Win");
        var vk = (VirtualKey)key;
        parts.Add(vk switch
        {
            >= VirtualKey.Number0 and <= VirtualKey.Number9 => ((char)key).ToString(),
            >= VirtualKey.A and <= VirtualKey.Z => ((char)key).ToString(),
            >= VirtualKey.NumberPad0 and <= VirtualKey.NumberPad9 => $"Num {key - (int)VirtualKey.NumberPad0}",
            _ => vk.ToString(),
        });
        return string.Join('+', parts);
    }

    private void UpdateHotkeyButton()
    {
        var s = AppSettings.Current;
        HotkeyButton.Content = _capturing ? Loc.Get("overlay.hotkey.press") : HotkeyName(s.OverlayHotkeyMods, s.OverlayHotkeyKey);
    }

    private void HotkeyButton_Click(object sender, RoutedEventArgs e)
    {
        _capturing = true;
        HotkeyBar.IsOpen = false;
        UpdateHotkeyButton();
    }

    private void HotkeyButton_LostFocus(object sender, RoutedEventArgs e)
    {
        _capturing = false;
        UpdateHotkeyButton();
    }

    private static bool IsDown(VirtualKey key) =>
        InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(CoreVirtualKeyStates.Down);

    private void HotkeyButton_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (!_capturing)
            return;
        e.Handled = true;
        var key = e.Key;
        if (key == VirtualKey.Escape)
        {
            _capturing = false;
            UpdateHotkeyButton();
            return;
        }
        // Wait for the key that goes with the modifiers.
        if (key is VirtualKey.Control or VirtualKey.Shift or VirtualKey.Menu or VirtualKey.LeftWindows
            or VirtualKey.RightWindows or VirtualKey.LeftControl or VirtualKey.RightControl or VirtualKey.LeftShift
            or VirtualKey.RightShift or VirtualKey.LeftMenu or VirtualKey.RightMenu)
            return;

        int mods = (IsDown(VirtualKey.Control) ? ModControl : 0)
            | (IsDown(VirtualKey.Menu) ? ModAlt : 0)
            | (IsDown(VirtualKey.Shift) ? ModShift : 0)
            | (IsDown(VirtualKey.LeftWindows) || IsDown(VirtualKey.RightWindows) ? ModWin : 0);
        bool functionKey = key >= VirtualKey.F1 && key <= VirtualKey.F24;
        // A plain key would fire while typing in chat or a search box.
        if (mods == 0 && !functionKey)
        {
            ShowHotkeyMessage(InfoBarSeverity.Warning, Loc.Get("overlay.hotkey.needs_modifier"));
            return;
        }
        _capturing = false;
        SaveHotkey(mods, (int)key);
    }

    private void HotkeyReset_Click(object sender, RoutedEventArgs e)
    {
        _capturing = false;
        SaveHotkey(AppSettings.DefaultHotkeyMods, AppSettings.DefaultHotkeyKey);
    }

    private async void SaveHotkey(int mods, int key)
    {
        AppSettings.Current.OverlayHotkeyMods = mods;
        AppSettings.Current.OverlayHotkeyKey = key;
        AppSettings.Save();
        UpdateHotkeyButton();
        HotkeyBar.IsOpen = false;

        // The service checks the settings once a second and reports whether
        // Windows accepted the combination.
        await Task.Delay(2000);
        if (ReadHotkeyStatus() is { } status && status.Mods == mods && status.Key == key && !status.Ok)
            ShowHotkeyMessage(InfoBarSeverity.Error, Loc.Format("overlay.hotkey.taken", HotkeyName(mods, key)));
    }

    private static (int Mods, int Key, bool Ok)? ReadHotkeyStatus()
    {
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(ProfileStore.DataDir, "overlay.status")));
            var root = doc.RootElement;
            return (root.GetProperty("hotkey_mods").GetInt32(), root.GetProperty("hotkey_key").GetInt32(),
                root.GetProperty("hotkey_ok").GetBoolean());
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException
                                      or KeyNotFoundException or InvalidOperationException)
        {
            return null; // service not running yet, or an older one
        }
    }

    private void ShowHotkeyMessage(InfoBarSeverity severity, string message)
    {
        HotkeyBar.Severity = severity;
        HotkeyBar.Message = message;
        HotkeyBar.IsOpen = true;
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
