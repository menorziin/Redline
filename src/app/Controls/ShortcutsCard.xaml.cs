using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;
using Redline.Localization;
using Redline.Services;

namespace Redline.Controls;

// The overlay's and the quick panel's shortcuts. Both are saved right away
// to settings.json, which the service reads about once a second.
public sealed partial class ShortcutsCard : UserControl
{
    private Button? _capturing; // the shortcut button waiting for a key

    public ShortcutsCard()
    {
        InitializeComponent();
        AutomationProperties.SetName(HotkeyButton, Loc.Get("overlay.hotkey"));
        AutomationProperties.SetName(PanelHotkeyButton, Loc.Get("overlay.panel_hotkey"));
        Loaded += (_, _) =>
        {
            _capturing = null;
            UpdateHotkeyButtons();
            HotkeyBar.IsOpen = false;
            PanelHotkeyBar.IsOpen = false;
        };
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
    private bool IsPanel(object sender) =>
        ReferenceEquals(sender, PanelHotkeyButton) || ReferenceEquals(sender, PanelHotkeyReset);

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
}
