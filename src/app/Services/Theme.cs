using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.UI;

namespace Redline.Services;

// Redline is dark only (App.xaml sets RequestedTheme="Dark"). This keeps the
// parts the app theme doesn't reach dark too.
public static class Theme
{
    // The caption buttons are drawn by the system and don't follow the app
    // theme.
    public static void Apply(Window window)
    {
        if (window.Content is FrameworkElement root)
            root.RequestedTheme = ElementTheme.Dark;
        AppWindowTitleBar bar = window.AppWindow.TitleBar;
        bar.ButtonBackgroundColor = Colors.Transparent;
        bar.ButtonInactiveBackgroundColor = Colors.Transparent;
        bar.ButtonForegroundColor = Colors.White;
        bar.ButtonHoverForegroundColor = Colors.White;
        bar.ButtonPressedForegroundColor = Colors.White;
        bar.ButtonInactiveForegroundColor = Color.FromArgb(0xFF, 0x80, 0x80, 0x80);
        bar.ButtonHoverBackgroundColor = Color.FromArgb(0x18, 0xFF, 0xFF, 0xFF);
        bar.ButtonPressedBackgroundColor = Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF);
    }

    // A ContentDialog opens in the popup layer, outside the window content:
    // every dialog goes through here so it gets the app's style and theme.
    public static ContentDialog Dialog(XamlRoot xamlRoot) => new()
    {
        XamlRoot = xamlRoot,
        Style = (Style)Application.Current.Resources["DefaultContentDialogStyle"],
        RequestedTheme = ElementTheme.Dark,
    };
}
