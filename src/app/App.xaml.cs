using Microsoft.UI.Xaml;
using Redline.Services;

namespace Redline;

public partial class App : Application
{
    private MainWindow? _window;

    public App()
    {
        InitializeComponent();
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        Gpu.Initialize();
        // The service keeps the profile applied after the window closes.
        Autostart.StartService();

        _window = new MainWindow();
        _window.Closed += (_, _) => Gpu.Shutdown();
        _window.Activate();
    }
}
