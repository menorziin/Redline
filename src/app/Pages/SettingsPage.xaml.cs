using System.Diagnostics;
using System.Net.Http;
using System.Reflection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using Redline.Localization;
using Redline.Services;
using Windows.ApplicationModel.DataTransfer;

namespace Redline.Pages;

public sealed partial class SettingsPage : Page
{
    private bool _loading;

    public SettingsPage()
    {
        InitializeComponent();
        // The switches sit next to their labels; screen readers get the
        // label as their name.
        AutomationProperties.SetName(LanguageBox, Loc.Get("settings.language"));
        AutomationProperties.SetName(AutostartSwitch, Loc.Get("settings.autostart"));
        AutomationProperties.SetName(GameNoticeSwitch, Loc.Get("settings.game_notice"));
        AutomationProperties.SetName(AutoUpdateSwitch, Loc.Get("settings.updates.auto"));
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        _loading = true;

        LanguageBox.Items.Clear();
        LanguageBox.Items.Add(Loc.Get("settings.language.system"));
        foreach (var (_, name) in Loc.Languages)
            LanguageBox.Items.Add(name);
        int lang = Array.FindIndex(Loc.Languages, l => l.Tag == AppSettings.Current.Language);
        LanguageBox.SelectedIndex = lang + 1;
        RestartBar.IsOpen = false;

        AutostartSwitch.IsOn = Autostart.IsEnabled;
        GameNoticeSwitch.IsOn = AppSettings.Current.GameNotifications;
        AutoUpdateSwitch.IsOn = AppSettings.Current.UpdateCheck;
        _loading = false;
        ShowUpdate(Updater.Pending);
        UpdateServiceStatus();

        string version = Assembly.GetExecutingAssembly()
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "dev";
        VersionText.Text = $"Redline {version.Split('+')[0]}";
    }

    // --- Updates --------------------------------------------------------

    // Empty until there's something to say, so it takes no room.
    private void SetUpdateStatus(string text)
    {
        UpdateStatus.Text = text;
        UpdateStatus.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ShowUpdate(UpdateInfo? update)
    {
        UpdateProgress.Visibility = Visibility.Collapsed;
        if (update is null)
        {
            SetUpdateStatus(Updater.Checked ? Loc.Get("settings.updates.latest") : "");
            InstallUpdateButton.Visibility = Visibility.Collapsed;
            UpdateNotesWell.Visibility = Visibility.Collapsed;
            return;
        }
        SetUpdateStatus(Loc.Format("settings.updates.available", update.Name));
        InstallUpdateButton.Content = Loc.Get("settings.updates.install");
        InstallUpdateButton.Visibility = Visibility.Visible;
        InstallUpdateButton.IsEnabled = true;
        UpdateNotes.Text = Updater.PlainNotes(Updater.NotesFor(update.Notes, Loc.Current));
        UpdateNotesWell.Visibility = string.IsNullOrWhiteSpace(update.Notes) ? Visibility.Collapsed : Visibility.Visible;
    }

    private async void CheckUpdates_Click(object sender, RoutedEventArgs e)
    {
        CheckUpdatesButton.IsEnabled = false;
        SetUpdateStatus(Loc.Get("settings.updates.checking"));
        try
        {
            ShowUpdate(await Updater.CheckNowAsync());
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException
                                       or KeyNotFoundException or InvalidOperationException)
        {
            Log.Warn($"update check failed: {ex.Message}");
            SetUpdateStatus(Loc.Get("settings.updates.check_failed"));
        }
        finally
        {
            CheckUpdatesButton.IsEnabled = true;
        }
    }

    private async void InstallUpdate_Click(object sender, RoutedEventArgs e)
    {
        if (Updater.Pending is not { } update)
            return;
        // A release without the setup or its checksum: send to its page.
        if (update.SetupUrl is null || update.SumsUrl is null)
        {
            try
            {
                Process.Start(new ProcessStartInfo(update.PageUrl) { UseShellExecute = true });
            }
            catch (System.ComponentModel.Win32Exception ex)
            {
                Log.Warn($"could not open {update.PageUrl}: {ex.Message}");
            }
            return;
        }
        InstallUpdateButton.IsEnabled = false;
        CheckUpdatesButton.IsEnabled = false;
        UpdateProgress.Value = 0;
        UpdateProgress.Visibility = Visibility.Visible;
        SetUpdateStatus(Loc.Get("settings.updates.downloading"));
        try
        {
            await Updater.DownloadAndRunAsync(update, new Progress<double>(v => UpdateProgress.Value = v));
            // The setup closes the app anyway; leaving now avoids its prompt.
            Application.Current.Exit();
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException
                                       or InvalidDataException or InvalidOperationException
                                       or System.ComponentModel.Win32Exception)
        {
            Log.Warn($"update failed: {ex.Message}");
            UpdateProgress.Visibility = Visibility.Collapsed;
            SetUpdateStatus(ex is InvalidDataException
                ? Loc.Get("settings.updates.bad_checksum")
                : Loc.Get("settings.updates.download_failed"));
            InstallUpdateButton.IsEnabled = true;
            CheckUpdatesButton.IsEnabled = true;
        }
    }

    private void AutoUpdateSwitch_Toggled(object sender, RoutedEventArgs e)
    {
        if (_loading)
            return;
        AppSettings.Current.UpdateCheck = AutoUpdateSwitch.IsOn;
        AppSettings.Save();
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
        var resources = Application.Current.Resources;
        ServicePill.Style = (Style)resources[running ? "PillGoodBorderStyle" : "PillWarnBorderStyle"];
        ServiceStatus.Foreground = (Brush)resources[running ? "RedlineGoodTextBrush" : "RedlineWarnTextBrush"];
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
            ReportStatus.Visibility = Visibility.Visible;
            return;
        }
        var package = new DataPackage();
        package.SetText(report);
        Clipboard.SetContent(package);
        ReportStatus.Text = Loc.Get("settings.report.copied");
        ReportStatus.Visibility = Visibility.Visible;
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
