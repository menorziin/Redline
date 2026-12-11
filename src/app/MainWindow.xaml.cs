using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Redline.Localization;
using Redline.Pages;
using Redline.Services;

namespace Redline;

public sealed partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();

        SystemBackdrop = new MicaBackdrop();
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);

        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "redline.ico"));
        AppWindow.Resize(new Windows.Graphics.SizeInt32(1100, 760));
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.PreferredMinimumWidth = 760;
            presenter.PreferredMinimumHeight = 520;
        }

        Nav.Loaded += (_, _) =>
        {
            if (Nav.SettingsItem is NavigationViewItem settings)
                settings.Content = Loc.Get("nav.settings");
        };
        ContentFrame.Navigate(typeof(DashboardPage));
        Activated += CheckForUpdateOnce;
    }

    // Once per launch look for a new release, if the daily check is due
    // (it stays due while an update waits). A failure only goes to the log.
    private bool _updateChecked;

    private async void CheckForUpdateOnce(object sender, WindowActivatedEventArgs args)
    {
        if (_updateChecked)
            return;
        _updateChecked = true;
        if (!Updater.AutoCheckDue)
            return;
        try
        {
            if (await Updater.CheckNowAsync() is { } update)
            {
                UpdateBar.Message = Loc.Format("settings.updates.available", update.Name);
                UpdateBar.IsOpen = true;
            }
        }
        catch (Exception e) when (e is System.Net.Http.HttpRequestException or TaskCanceledException
                                      or System.Text.Json.JsonException or KeyNotFoundException or InvalidOperationException)
        {
            Log.Warn($"update check failed: {e.Message}");
        }
    }

    private void UpdateBarView_Click(object sender, RoutedEventArgs e)
    {
        UpdateBar.IsOpen = false;
        Nav.SelectedItem = Nav.SettingsItem;
    }

    private void Nav_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        Type page = args.IsSettingsSelected
            ? typeof(SettingsPage)
            : (args.SelectedItemContainer?.Tag as string) switch
            {
                "graphics" => typeof(GraphicsPage),
                "display" => typeof(DisplayPage),
                "tuning" => typeof(TuningPage),
                "overlay" => typeof(OverlayPage),
                _ => typeof(DashboardPage),
            };
        if (ContentFrame.CurrentSourcePageType != page)
            ContentFrame.Navigate(page, null, new EntranceNavigationTransitionInfo());
    }
}
