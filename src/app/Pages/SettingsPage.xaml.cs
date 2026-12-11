using System.Diagnostics;
using System.Reflection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using Redline.Localization;
using Redline.Services;
using Windows.ApplicationModel.DataTransfer;

namespace Redline.Pages;

public sealed partial class SettingsPage : Page
{
    private static readonly string[] Themes = ["system", "light", "dark"];
    private bool _loading;

    public SettingsPage()
    {
        InitializeComponent();
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        _loading = true;

        ThemeRadio.SelectedIndex = Math.Max(Array.IndexOf(Themes, AppSettings.Current.Theme), 0);

        LanguageBox.Items.Clear();
        LanguageBox.Items.Add(Loc.Get("settings.language.system"));
        foreach (var (_, name) in Loc.Languages)
            LanguageBox.Items.Add(name);
        int lang = Array.FindIndex(Loc.Languages, l => l.Tag == AppSettings.Current.Language);
        LanguageBox.SelectedIndex = lang + 1;
        RestartBar.IsOpen = false;

        AutostartSwitch.IsOn = Autostart.IsEnabled;
        GameNoticeSwitch.IsOn = AppSettings.Current.GameNotifications;
        _loading = false;
        UpdateServiceStatus();

        string version = Assembly.GetExecutingAssembly()
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "dev";
        VersionText.Text = $"Redline {version.Split('+')[0]}";
    }

    private void ThemeRadio_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || ThemeRadio.SelectedIndex < 0)
            return;
        AppSettings.Current.Theme = Themes[ThemeRadio.SelectedIndex];
        AppSettings.Save();
        if (App.MainWindowInstance is { } window)
            Theme.Apply(window, AppSettings.Current.Theme);
    }

    private void LanguageBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || LanguageBox.SelectedIndex < 0)
            return;
        string setting = LanguageBox.SelectedIndex == 0 ? "system" : Loc.Languages[LanguageBox.SelectedIndex - 1].Tag;
        AppSettings.Current.Language = setting;
        AppSettings.Save();
        // Strings are loaded once at startup, so a new language needs a restart.
        RestartBar.IsOpen = Loc.Resolve(setting) != Loc.Current;
    }

    private void Restart_Click(object sender, RoutedEventArgs e)
    {
        string exe = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "Redline.exe");
        Process.Start(new ProcessStartInfo(exe) { UseShellExecute = false });
        Application.Current.Exit();
    }

    private void UpdateServiceStatus()
    {
        bool running = Autostart.IsServiceRunning();
        ServiceStatus.Text = Loc.Get(running ? "settings.service.running" : "settings.service.stopped");
        StartServiceButton.Visibility = running ? Visibility.Collapsed : Visibility.Visible;
    }

    private void AutostartSwitch_Toggled(object sender, RoutedEventArgs e)
    {
        if (!_loading)
            Autostart.Set(AutostartSwitch.IsOn);
    }

    // The service rereads this setting whenever a game starts.
    private void GameNoticeSwitch_Toggled(object sender, RoutedEventArgs e)
    {
        if (_loading)
            return;
        AppSettings.Current.GameNotifications = GameNoticeSwitch.IsOn;
        AppSettings.Save();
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
            ReportStatus.Text = Loc.Get("settings.report.unavailable");
            return;
        }
        var package = new DataPackage();
        package.SetText(report);
        Clipboard.SetContent(package);
        ReportStatus.Text = Loc.Get("settings.report.copied");
    }

    private void OpenLogs_Click(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(Log.Dir);
        Process.Start(new ProcessStartInfo(Log.Dir) { UseShellExecute = true });
    }

    private void OpenDataFolder_Click(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(ProfileStore.DataDir);
        Process.Start(new ProcessStartInfo(ProfileStore.DataDir) { UseShellExecute = true });
    }
}
