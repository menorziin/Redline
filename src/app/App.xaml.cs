using Microsoft.UI.Xaml;
using Redline.Localization;
using Redline.Services;

namespace Redline;

public partial class App : Application
{
    private MainWindow? _window;
    private PanelWindow? _panel;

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
        Log.Open();
        string version = typeof(App).Assembly
            .GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
            .OfType<System.Reflection.AssemblyInformationalVersionAttribute>().FirstOrDefault()?.InformationalVersion ?? "dev";
        Log.Info($"Redline {version.Split('+')[0]} starting, language {Loc.Current}, theme {AppSettings.Current.Theme}");

        UnhandledException += (_, e) => Log.Error($"unhandled exception: {e.Exception}");
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Error($"unhandled exception: {e.ExceptionObject}");
        TaskScheduler.UnobservedTaskException += (_, e) => Log.Error($"unobserved task exception: {e.Exception}");

        // Ctrl+Alt+R: the service starts the app as the quick panel. One panel
        // process at a time; a second start only shows the running one.
        if (Environment.GetCommandLineArgs().Contains("--panel"))
        {
            var toggle = new EventWaitHandle(false, EventResetMode.AutoReset, PanelWindow.ToggleEventName, out bool created);
            if (!created)
            {
                toggle.Set();
                Exit();
                return;
            }
            Log.Info("panel: starting");
            if (!Gpu.Initialize())
                Log.Error($"GPU initialization failed: {Gpu.StatusName(Gpu.InitStatus)}");
            _panel = new PanelWindow(toggle);
            Theme.Apply(_panel, AppSettings.Current.Theme);
            _panel.ShowPanel();
            return;
        }

        if (!Gpu.Initialize())
            Log.Error($"GPU initialization failed: {Gpu.StatusName(Gpu.InitStatus)}");
        // The service keeps the profile applied after the window closes.
        Autostart.StartService();

        _window = new MainWindow();
        _window.Closed += (_, _) => Gpu.Shutdown();
        Theme.Apply(_window, AppSettings.Current.Theme);
        _window.Activate();
    }

    public static MainWindow? MainWindowInstance => (Current as App)?._window;
}
