using Microsoft.UI.Xaml;
using Redline.Localization;
using Redline.Services;

namespace Redline;

public partial class App : Application
{
    private MainWindow? _window;

    public App()
    {
        AppSettings.Load();
        Loc.Initialize(AppSettings.Current.Language);
        // Built-in control text (toggle states, the Settings item) follows
        // this, so it matches the app language. Must be set before any UI.
        try
        {
            Microsoft.Windows.Globalization.ApplicationLanguages.PrimaryLanguageOverride = Loc.Current;
        }
        catch (Exception)
        {
            // Not fatal: only system control strings stay in the OS language.
        }
        InitializeComponent();
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        Gpu.Initialize();
        // The service keeps the profile applied after the window closes.
        Autostart.StartService();

        _window = new MainWindow();
        _window.Closed += (_, _) => Gpu.Shutdown();
        Theme.Apply(_window, AppSettings.Current.Theme);
        _window.Activate();
    }

    public static MainWindow? MainWindowInstance => (Current as App)?._window;
}
