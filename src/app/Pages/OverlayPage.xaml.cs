using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Navigation;
using Windows.System;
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
        ["fps", "gpu_usage", "gpu_temp", "gpu_hotspot", "gpu_power", "gpu_clock", "vram", "cpu_usage", "ram", "fan",
         "frametime", "cpu_temp", "cpu_power"];

    private static readonly string[] Positions = ["top_left", "top_center", "top_right", "bottom_left", "bottom_right"];

    private static readonly string[] Modes = ["off", "games", "always"];

    private static readonly string[] Layouts = ["vertical", "horizontal"];

    private readonly List<(string Name, CheckBox Box)> _checks = [];
    private bool _loading;
    private Button? _capturing; // the shortcut button waiting for a key

    public OverlayPage()
    {
        InitializeComponent();
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        _loading = true;
        var settings = AppSettings.Current;
        ModeBox.Items.Clear();
        foreach (var m in Modes)
            ModeBox.Items.Add(Loc.Get($"overlay.mode.{m}"));
        string mode = settings.OverlayMode ?? (settings.OverlayEnabled ? "games" : "off");
        ModeBox.SelectedIndex = Math.Max(Array.IndexOf(Modes, mode), 0);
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
        _capturing = null;
        UpdateHotkeyButtons();
        HotkeyBar.IsOpen = false;
        PanelHotkeyBar.IsOpen = false;
        UpdateFrametime();
        _loading = false;
    }

    // --- Frame time helper ----------------------------------------------

    private void UpdateFrametime()
    {
        bool enabled = AppSettings.Current.FrametimeEnabled;
        bool running = FrametimeHelper.IsRunning();
        FrametimeButton.Content = Loc.Get(enabled ? "overlay.frametime.disable" : "overlay.frametime.enable");
        FrametimeStatus.Text = Loc.Get(running ? "overlay.frametime.on"
            : enabled ? "overlay.frametime.stopped"
            : "overlay.frametime.off");
        UpdateCpuTemp(running);
    }

    private void UpdateCpuTemp(bool helperRunning)
    {
        bool installed = FrametimeHelper.IsPawnIoInstalled();
        PawnIoButton.Visibility = installed || !FrametimeHelper.CanInstallPawnIo ? Visibility.Collapsed : Visibility.Visible;
        CpuTempStatus.Text = FrametimeHelper.CpuTemperature() is { } celsius
            ? Loc.Format("overlay.cputemp.reading", Math.Round(celsius).ToString("0"))
            : !installed ? Loc.Get("overlay.cputemp.not_installed")
            : !helperRunning ? Loc.Get("overlay.cputemp.needs_helper")
            : Loc.Get("overlay.cputemp.waiting");
    }

    private async void PawnIoButton_Click(object sender, RoutedEventArgs e)
    {
        PawnIoButton.IsEnabled = false;
        try
        {
            if (!await FrametimeHelper.InstallPawnIoAsync())
            {
                CpuTempStatus.Text = Loc.Get("overlay.cputemp.install_failed");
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
                FrametimeStatus.Text = Loc.Get("overlay.frametime.failed");
                return;
            }
            UpdateFrametime();
        }
        finally
        {
            FrametimeButton.IsEnabled = true;
        }
    }

    // --- Hotkey ---------------------------------------------------------
    //
    // Always Ctrl+Alt plus one key the user picks: a letter, a digit or
    // F1-F12. Ctrl+Alt is also AltGr, which types characters on many
    // layouts (on ABNT2, Ctrl+Alt+Q is "/"), so a key that types something
    // with AltGr on the user's keyboard is refused: the hotkey would eat it.

    private static string KeyName(int key) => (VirtualKey)key switch
    {
        >= VirtualKey.Number0 and <= VirtualKey.Number9 => ((char)key).ToString(),
        >= VirtualKey.A and <= VirtualKey.Z => ((char)key).ToString(),
        var vk => vk.ToString(),
    };

    public static string HotkeyName(int key) => $"Ctrl+Alt+{KeyName(key)}";

    private static bool IsAllowedKey(VirtualKey key) =>
        key is >= VirtualKey.A and <= VirtualKey.Z
            or >= VirtualKey.Number0 and <= VirtualKey.Number9
            or >= VirtualKey.F1 and <= VirtualKey.F12;

    [DllImport("user32.dll")]
    private static extern nint GetKeyboardLayout(uint thread);

    [DllImport("user32.dll", EntryPoint = "MapVirtualKeyExW")]
    private static extern uint MapVirtualKeyEx(uint code, uint mapType, nint layout);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int ToUnicodeEx(uint vk, uint scan, byte[] keyState, [Out] char[] buffer, int size,
        uint flags, nint layout);

    // What Ctrl+Alt+key types on the current keyboard layout, if anything.
    private static string? AltGrCharacter(int key)
    {
        nint layout = GetKeyboardLayout(0);
        var state = new byte[256];
        state[0x11] = 0x80; // VK_CONTROL
        state[0x12] = 0x80; // VK_MENU
        state[0xA2] = 0x80; // VK_LCONTROL
        state[0xA5] = 0x80; // VK_RMENU, the AltGr key
        var buffer = new char[8];
        uint scan = MapVirtualKeyEx((uint)key, 0, layout); // MAPVK_VK_TO_VSC
        // Flag 4 (Windows 10 1607+): do not change the keyboard state, so
        // dead keys are not left pending for the next real keystroke.
        int n = ToUnicodeEx((uint)key, scan, state, buffer, buffer.Length, 4, layout);
        if (n == 0)
            return null;
        string typed = new string(buffer, 0, Math.Abs(n));
        return typed.Any(c => !char.IsControl(c)) ? typed : null;
    }

    // Two shortcuts, both Ctrl+Alt plus a key: the overlay's and the quick
    // panel's. The service reads both keys from the settings.
    private bool IsPanel(object sender) => sender == PanelHotkeyButton || sender == PanelHotkeyReset;

    private static int GetKey(bool panel) =>
        panel ? AppSettings.Current.PanelHotkeyKey : AppSettings.Current.OverlayHotkeyKey;

    private InfoBar BarFor(bool panel) => panel ? PanelHotkeyBar : HotkeyBar;

    private void UpdateHotkeyButtons()
    {
        HotkeyButton.Content = _capturing == HotkeyButton ? Loc.Get("overlay.hotkey.press") : KeyName(GetKey(false));
        PanelHotkeyButton.Content = _capturing == PanelHotkeyButton ? Loc.Get("overlay.hotkey.press") : KeyName(GetKey(true));
    }

    private void HotkeyButton_Click(object sender, RoutedEventArgs e)
    {
        _capturing = (Button)sender;
        BarFor(IsPanel(sender)).IsOpen = false;
        UpdateHotkeyButtons();
    }

    private void HotkeyButton_LostFocus(object sender, RoutedEventArgs e)
    {
        if (ReferenceEquals(_capturing, sender))
            _capturing = null;
        UpdateHotkeyButtons();
    }

    private void HotkeyButton_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (!ReferenceEquals(_capturing, sender))
            return;
        e.Handled = true;
        bool panel = IsPanel(sender);
        var key = e.Key;
        if (key == VirtualKey.Escape)
        {
            _capturing = null;
            UpdateHotkeyButtons();
            return;
        }
        // Pressing Ctrl and Alt along with the key is natural: wait for it.
        if (key is VirtualKey.Control or VirtualKey.Menu or VirtualKey.Shift or VirtualKey.LeftControl
            or VirtualKey.RightControl or VirtualKey.LeftMenu or VirtualKey.RightMenu or VirtualKey.LeftShift
            or VirtualKey.RightShift or VirtualKey.LeftWindows or VirtualKey.RightWindows)
            return;
        if (!IsAllowedKey(key))
        {
            ShowHotkeyMessage(panel, InfoBarSeverity.Warning, Loc.Get("overlay.hotkey.invalid_key"));
            return;
        }
        if (AltGrCharacter((int)key) is { } typed)
        {
            ShowHotkeyMessage(panel, InfoBarSeverity.Warning, Loc.Format("overlay.hotkey.altgr", KeyName((int)key), typed));
            return;
        }
        if ((int)key == GetKey(!panel))
        {
            ShowHotkeyMessage(panel, InfoBarSeverity.Warning, Loc.Format("overlay.hotkey.same", HotkeyName((int)key)));
            return;
        }
        _capturing = null;
        SaveHotkey(panel, (int)key);
    }

    private void HotkeyReset_Click(object sender, RoutedEventArgs e)
    {
        _capturing = null;
        bool panel = IsPanel(sender);
        int key = panel ? AppSettings.DefaultPanelHotkeyKey : AppSettings.DefaultHotkeyKey;
        if (key == GetKey(!panel))
        {
            // The other shortcut took this one's default.
            ShowHotkeyMessage(panel, InfoBarSeverity.Warning, Loc.Format("overlay.hotkey.same", HotkeyName(key)));
            UpdateHotkeyButtons();
            return;
        }
        SaveHotkey(panel, key);
    }

    private async void SaveHotkey(bool panel, int key)
    {
        if (panel)
        {
            AppSettings.Current.PanelHotkeyKey = key;
        }
        else
        {
            AppSettings.Current.OverlayHotkeyMods = AppSettings.HotkeyMods;
            AppSettings.Current.OverlayHotkeyKey = key;
        }
        AppSettings.Save();
        UpdateHotkeyButtons();
        BarFor(panel).IsOpen = false;
        if (panel)
            return;

        // The service checks the settings once a second and reports whether
        // Windows accepted the combination.
        await Task.Delay(2000);
        if (ReadHotkeyStatus() is { } status && status.Mods == AppSettings.HotkeyMods && status.Key == key && !status.Ok)
            ShowHotkeyMessage(false, InfoBarSeverity.Error, Loc.Format("overlay.hotkey.taken", HotkeyName(key)));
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

    private void ShowHotkeyMessage(bool panel, InfoBarSeverity severity, string message)
    {
        var bar = BarFor(panel);
        bar.Severity = severity;
        bar.Message = message;
        bar.IsOpen = true;
    }

    private void ModeBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ModeBox.SelectedIndex < 0)
            return;
        UpdateModeHint();
        if (_loading)
            return;
        string mode = Modes[ModeBox.SelectedIndex];
        AppSettings.Current.OverlayMode = mode;
        AppSettings.Current.OverlayEnabled = mode != "off"; // what older services read
        AppSettings.Save();
    }

    private void UpdateModeHint()
    {
        string mode = Modes[Math.Max(ModeBox.SelectedIndex, 0)];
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
        // The sliders' Value in XAML can raise this before the rest exists.
        if (ScaleValue is null || OpacityValue is null)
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
