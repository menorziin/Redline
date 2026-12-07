using System.Diagnostics;
using System.Reflection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using Redline.Services;
using Windows.ApplicationModel.DataTransfer;

namespace Redline.Pages;

public sealed partial class SettingsPage : Page
{
    private bool _loading;

    public SettingsPage()
    {
        InitializeComponent();
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        _loading = true;
        AutostartSwitch.IsOn = Autostart.IsEnabled;
        _loading = false;
        UpdateServiceStatus();

        string version = Assembly.GetExecutingAssembly()
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "dev";
        VersionText.Text = $"Redline {version.Split('+')[0]}";
    }

    private void UpdateServiceStatus()
    {
        bool running = Autostart.IsServiceRunning();
        ServiceStatus.Text = running ? "The service is running." : "The service is not running.";
        StartServiceButton.Visibility = running ? Visibility.Collapsed : Visibility.Visible;
    }

    private void AutostartSwitch_Toggled(object sender, RoutedEventArgs e)
    {
        if (!_loading)
            Autostart.Set(AutostartSwitch.IsOn);
    }

    private async void StartService_Click(object sender, RoutedEventArgs e)
    {
        Autostart.StartService();
        await Task.Delay(500);
        UpdateServiceStatus();
    }

    private void CopyReport_Click(object sender, RoutedEventArgs e)
    {
        string report = Gpu.Report();
        if (string.IsNullOrEmpty(report))
        {
            ReportStatus.Text = "The report is not available: the driver could not be reached.";
            return;
        }
        var package = new DataPackage();
        package.SetText(report);
        Clipboard.SetContent(package);
        ReportStatus.Text = "Report copied to the clipboard.";
    }

    private void OpenDataFolder_Click(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(ProfileStore.DataDir);
        Process.Start(new ProcessStartInfo(ProfileStore.DataDir) { UseShellExecute = true });
    }
}
