using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.UI;

namespace Redline.Services;

public static class Theme
{
    public static ElementTheme FromSetting(string setting) => setting switch
    {
        "light" => ElementTheme.Light,
        "dark" => ElementTheme.Dark,
        _ => ElementTheme.Default,
    };

    // Applies the theme to the window content and to the caption buttons,
    // which are drawn by the system and do not follow RequestedTheme.
    private static Window? _hooked;

    public static void Apply(Window window, string setting)
    {
        if (window.Content is not FrameworkElement root)
            return;
        root.RequestedTheme = FromSetting(setting);
        UpdateCaptionButtons(window);
        if (_hooked != window)
        {
            // Follows Windows switching between light and dark while open.
            root.ActualThemeChanged += (_, _) => UpdateCaptionButtons(window);
            _hooked = window;
        }
    }

    // A ContentDialog opens in the popup layer, outside the window content,
    // so it does not inherit the theme the user picked and renders in the
    // system one: a light dialog with dark-theme buttons over a dark app.
    // Every dialog goes through here to match the page that opened it.
    public static ContentDialog Dialog(XamlRoot xamlRoot)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = xamlRoot,
            Style = (Style)Application.Current.Resources["DefaultContentDialogStyle"],
        };
        if (xamlRoot.Content is FrameworkElement root)
            dialog.RequestedTheme = root.ActualTheme;
        return dialog;
    }

    private static void UpdateCaptionButtons(Window window)
    {
        if (window.Content is not FrameworkElement root)
            return;
        AppWindowTitleBar bar = window.AppWindow.TitleBar;
        bool dark = root.ActualTheme == ElementTheme.Dark;
        Color fg = dark ? Colors.White : Colors.Black;
        bar.ButtonBackgroundColor = Colors.Transparent;
        bar.ButtonInactiveBackgroundColor = Colors.Transparent;
        bar.ButtonForegroundColor = fg;
        bar.ButtonHoverForegroundColor = fg;
        bar.ButtonPressedForegroundColor = fg;
        bar.ButtonInactiveForegroundColor = dark ? Color.FromArgb(0xFF, 0x80, 0x80, 0x80) : Color.FromArgb(0xFF, 0x90, 0x90, 0x90);
        bar.ButtonHoverBackgroundColor = dark ? Color.FromArgb(0x18, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x10, 0x00, 0x00, 0x00);
        bar.ButtonPressedBackgroundColor = dark ? Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x20, 0x00, 0x00, 0x00);
    }
}
