using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using Redline.Controls;
using Redline.Localization;
using Redline.Services;
using Redline.Shared;
using static Redline.Native.RedlineNative;

namespace Redline.Pages;

public sealed partial class DashboardPage : Page
{
    // The pills under "Active features", in the Graphics page's order.
    private static readonly (Feature Feature, string Key)[] Features =
    [
        (Feature.FsrMlUpscaling, "fsr_upscaling"),
        (Feature.FsrMlFrameGen, "fsr_framegen"),
        (Feature.AntiLag, "anti_lag"),
        (Feature.Chill, "chill"),
        (Feature.Boost, "boost"),
        (Feature.Afmf, "afmf"),
        (Feature.ImageSharpening, "sharpening"),
        (Feature.Frtc, "frtc"),
        (Feature.EnhancedSync, "enhanced_sync"),
    ];

    private static readonly string[] PresetKeys = ["power_saver", "quiet", "balanced", "turbo", "rage"];

    // Frames shown in the graph, newest on the right.
    private const int GraphFrames = 240;
    // Features are read from the driver on arrival and then every few
    // seconds, not every second.
    private const int FeatureRefreshSeconds = 5;

    private double _tempMax = 110;
    private int _ticks;
    private bool _readingFeatures;
    private int _gamePid;
    private string _gameName = "";

    public DashboardPage()
    {
        InitializeComponent();
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        HotkeyText.Text = ShortcutsCard.HotkeyName(AppSettings.Current.PanelHotkeyKey);
        LoadProfile();
        FrameGraph.Capacity = GraphFrames;
        FrameGraph.Maximum = 33;
        FrameGraph.MinSpan = 8; // ms: zoom in on the recent range, but not on noise

        if (!Gpu.IsReady)
        {
            GpuTitle.Text = Loc.Get("common.no_gpu");
            GpuLine.Text = "";
            ErrorBar.Message = Loc.Format("dashboard.driver_hint", Gpu.StatusName(Gpu.InitStatus));
            ErrorBar.IsOpen = true;
            FeaturesNone.Visibility = Visibility.Visible;
            RefreshFrametime();
            return;
        }
        GpuTitle.Text = Gpu.Name;
        var parts = new List<string>();
        if (Gpu.VramTotalMb > 0)
            parts.Add($"{VramGb():0} GB");
        string driver = string.IsNullOrEmpty(Gpu.SoftwareVersion) ? Gpu.DriverVersion : Gpu.SoftwareVersion;
        if (!string.IsNullOrEmpty(driver))
            parts.Add(Loc.Format("dashboard.driver", driver));
        GpuLine.Text = string.Join(" · ", parts);

        // Scale the gauges to what this card can reach, as reported by the driver.
        UsageHistory.Maximum = 100;
        PowerHistory.Maximum = Gpu.MetricRange(MetricFlags.Power) is { } power ? power.Max : 350;
        _tempMax = Gpu.MetricRange(MetricFlags.Temp) is { } temp ? temp.Max : 110;
        UsageHistory.Capacity = MetricsHistory.Seconds;
        PowerHistory.Capacity = MetricsHistory.Seconds;
        PowerHistory.MinSpan = 40; // W

        MetricsHistory.Start(DispatcherQueue);
        MetricsHistory.Updated += Refresh;
        _ticks = 0;
        RefreshFeatures();
        Refresh();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e) => MetricsHistory.Updated -= Refresh;

    private void Refresh()
    {
        if (++_ticks % FeatureRefreshSeconds == 0)
            RefreshFeatures();
        RefreshFrametime();
        RefreshSystem();

        if (MetricsHistory.Latest is not { } v)
            return;

        UsageText.Text = v.Valid.HasFlag(MetricFlags.Usage) ? $"{v.UsagePct:0}" : "—";
        UsageHistory.SetValues(MetricsHistory.Usage);
        PowerText.Text = v.Valid.HasFlag(MetricFlags.Power) ? $"{v.BoardPowerW:0}" : "—";
        PowerHistory.SetValues(MetricsHistory.Power);

        bool hasTemp = v.Valid.HasFlag(MetricFlags.Temp);
        TempText.Text = hasTemp ? $"{v.TempC:0}" : "—";
        var tempLine = new List<string>();
        if (v.Valid.HasFlag(MetricFlags.Hotspot))
            tempLine.Add($"{Loc.Get("dashboard.hotspot")} {v.HotspotC:0} °C");
        if (Gpu.MetricRange(MetricFlags.Temp) is not null)
            tempLine.Add(Loc.Format("dashboard.temp_limit", $"{_tempMax:0}"));
        HotspotText.Text = tempLine.Count > 0 ? string.Join(" · ", tempLine) : "—";
        double fraction = hasTemp && _tempMax > 0 ? Math.Clamp(v.TempC / _tempMax, 0, 1) : 0;
        TempBarFill.Width = new GridLength(fraction, GridUnitType.Star);
        TempBarRest.Width = new GridLength(1 - fraction, GridUnitType.Star);

        bool hasFan = v.Valid.HasFlag(MetricFlags.Fan);
        FanText.Text = hasFan ? $"{v.FanRpm}" : "—";
        FanNote.Visibility = hasFan && v.FanRpm == 0 ? Visibility.Visible : Visibility.Collapsed;

        ClockText.Text = v.Valid.HasFlag(MetricFlags.Clock) ? $"{v.ClockMhz} MHz" : "—";
        if (v.Valid.HasFlag(MetricFlags.Vram))
        {
            VramText.Text = Gpu.VramTotalMb > 0
                ? $"{v.VramUsedMb / 1024.0:0.0} / {VramGb():0} GB"
                : $"{v.VramUsedMb / 1024.0:0.0} GB";
        }
        else
        {
            VramText.Text = "—";
        }
    }

    // --- Frame time ------------------------------------------------------

    // FPS, average and 1% low the way the service's overlay works them out
    // (frametime.cpp, frameStatsRead): the average over the latest second
    // of frames, the 1% low from the slowest 1% of every frame kept.
    private void RefreshFrametime()
    {
        bool running = FrametimeHelper.IsRunning();
        int pid = 0;
        double[]? frames = running ? FrametimeHelper.RecentFrameTimes(1023, out pid) : null;
        if (frames is null)
        {
            FrameStats.Visibility = Visibility.Collapsed;
            GameText.Text = "";
            FrameGraph.SetValues([]);
            FrametimeOffText.Text = Loc.Get(running ? "dashboard.frametime.waiting" : "dashboard.frametime.off");
            OpenOverlayButton.Visibility = running ? Visibility.Collapsed : Visibility.Visible;
            FrametimeOff.Visibility = Visibility.Visible;
            return;
        }

        double sum = 0;
        int used = 0;
        for (int i = frames.Length - 1; i >= 0 && sum < 1000.0; i--)
        {
            sum += frames[i];
            used++;
        }
        double average = used > 0 ? sum / used : 0;
        double[] sorted = (double[])frames.Clone();
        Array.Sort(sorted);
        double p99 = sorted[(int)Math.Floor(0.99 * (sorted.Length - 1))];
        double low1 = p99 > 0 ? 1000.0 / p99 : 0;

        FpsRun.Text = average > 0 ? $"{Math.Round(1000.0 / average):0}" : "—";
        AvgRun.Text = $"{average:0.0}";
        LowRun.Text = $"{Math.Round(low1):0}";
        FrameStats.Visibility = Visibility.Visible;
        GameText.Text = GameName(pid);
        FrametimeOff.Visibility = Visibility.Collapsed;

        int keep = Math.Min(GraphFrames, frames.Length);
        FrameGraph.SetValues(frames[(frames.Length - keep)..]);
    }

    // The measured game's process name, looked up once per process.
    private string GameName(int pid)
    {
        if (pid == _gamePid)
            return _gameName;
        _gamePid = pid;
        _gameName = "";
        if (pid > 0)
        {
            try
            {
                using var process = Process.GetProcessById(pid);
                _gameName = process.ProcessName;
            }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException
                                          or System.ComponentModel.Win32Exception or NotSupportedException)
            {
                _gameName = "";
            }
        }
        return _gameName;
    }

    // --- CPU and system memory ---------------------------------------------

    private void RefreshSystem()
    {
        // Not from the GPU: the helper reads these through PawnIO. When
        // there's nothing, the tooltip says where to turn it on.
        var cpu = new List<string>();
        if (FrametimeHelper.CpuTemperature() is { } t)
            cpu.Add($"{t:0} °C");
        if (FrametimeHelper.CpuPower() is { } w)
            cpu.Add($"{w:0} W");
        CpuText.Text = cpu.Count > 0 ? string.Join(" · ", cpu) : "—";
        ToolTipService.SetToolTip(CpuPanel, cpu.Count == 0 ? Loc.Get("dashboard.cpu_temp.unavailable") : null);

        var status = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
        if (GlobalMemoryStatusEx(ref status) && status.TotalPhys > 0)
        {
            const double gb = 1024.0 * 1024 * 1024;
            ulong usedBytes = status.TotalPhys - status.AvailPhys;
            RamText.Text = $"{usedBytes / gb:0.0} / {status.TotalPhys / gb:0} GB";
        }
        else
        {
            RamText.Text = "—";
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatusEx
    {
        public uint Length;
        public uint MemoryLoad;
        public ulong TotalPhys;
        public ulong AvailPhys;
        public ulong TotalPageFile;
        public ulong AvailPageFile;
        public ulong TotalVirtual;
        public ulong AvailVirtual;
        public ulong AvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx buffer);

    // --- Features ----------------------------------------------------------

    // The driver answers one feature at a time and can be slow, so the
    // reads happen off the UI thread.
    private async void RefreshFeatures()
    {
        if (_readingFeatures || !Gpu.IsReady)
            return;
        _readingFeatures = true;
        try
        {
            var states = await Task.Run(() =>
                Features.Select(f => (f.Key, State: Gpu.GetFeature(f.Feature))).ToArray());
            var resources = Application.Current.Resources;
            FeaturePills.Children.Clear();
            foreach (var (key, state) in states)
            {
                if (!state.Supported)
                    continue;
                var text = new TextBlock
                {
                    Text = Loc.Get($"dashboard.feature.{key}"),
                    Style = (Style)resources["PillTextStyle"],
                };
                if (state.Enabled)
                    text.Foreground = (Brush)resources["RedlineAccentTextBrush"];
                FeaturePills.Children.Add(new Border
                {
                    Style = (Style)resources[state.Enabled ? "PillOnBorderStyle" : "PillBorderStyle"],
                    Child = text,
                });
            }
            FeaturesNone.Visibility = FeaturePills.Children.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        finally
        {
            _readingFeatures = false;
        }
    }

    // --- GPU profile -------------------------------------------------------

    // The saved profile (profile.json): its name on the header button and a
    // summary in the side card.
    private void LoadProfile()
    {
        Profile? profile = ProfileStore.Load();
        string name = ProfileName(profile);
        ProfileButtonText.Text = Loc.Format("dashboard.profile_button", name);
        ProfileTitle.Text = name;

        // Newer GPUs (RDNA 3/4) take offsets instead of absolute values: a
        // range that goes below zero is an offset (as on the Tuning page).
        GfxInfo? gfx = Gpu.IsReady ? Gpu.Gfx() : null;
        bool voltageOffset = gfx is { } gv && gv.Voltage.Min < 0;
        bool clockOffset = gfx is { } gc && gc.MaxFreq.Min < 0;
        string standard = Loc.Get("dashboard.default");

        ProfileVoltage.Text = profile?.Tuning.Gfx?.VoltageMv is int mv
            ? $"{(voltageOffset ? Signed(mv) : mv.ToString())} mV"
            : standard;
        ProfileMaxFreq.Text = profile?.Tuning.Gfx?.MaxMhz is int mhz
            ? $"{(clockOffset ? Signed(mhz) : mhz.ToString())} MHz"
            : standard;
        ProfileFan.Text = profile?.Tuning.Fan?.Curve is { Count: > 0 } curve
            ? Loc.Format("dashboard.fan_curve", curve.Count)
            : Loc.Get("dashboard.fan_auto");

        var resources = Application.Current.Resources;
        if (profile is null)
        {
            ProfileStartup.Text = "—";
            ProfileStartup.Foreground = (Brush)resources["RedlineTextSecondaryBrush"];
        }
        else
        {
            ProfileStartup.Text = Loc.Get(profile.ApplyOnStartup ? "dashboard.startup.on" : "dashboard.startup.off");
            ProfileStartup.Foreground = (Brush)resources[profile.ApplyOnStartup
                ? "RedlineGoodTextBrush" : "RedlineTextSecondaryBrush"];
        }
    }

    private static string Signed(int value) =>
        value > 0 ? $"+{value}" : value < 0 ? $"−{-value}" : "0";

    // "My tuning" for the user's own tuning, else the preset's name: the one
    // saved, or the one the driver reports when nothing is saved.
    private static string ProfileName(Profile? profile)
    {
        if (ProfileStore.IsCustom(profile))
            return Loc.Get("dashboard.profile.custom");
        string? key = profile?.Tuning.Preset;
        if (key is null || !PresetKeys.Contains(key))
        {
            key = Gpu.CurrentPreset() switch
            {
                Preset.PowerSaver => "power_saver",
                Preset.Quiet => "quiet",
                Preset.Turbo => "turbo",
                Preset.Rage => "rage",
                _ => "balanced",
            };
        }
        return Loc.Get($"dashboard.profile.{key}");
    }

    // --- Navigation ----------------------------------------------------------

    private void ProfileButton_Click(object sender, RoutedEventArgs e) => App.MainWindowInstance?.NavigateTo("tuning");

    private void OpenTuning_Click(object sender, RoutedEventArgs e) => App.MainWindowInstance?.NavigateTo("tuning");

    private void OpenGraphics_Click(object sender, RoutedEventArgs e) => App.MainWindowInstance?.NavigateTo("graphics");

    private void OpenOverlay_Click(object sender, RoutedEventArgs e) => App.MainWindowInstance?.NavigateTo("overlay");

    // The card's size in whole GB: the driver reports a little less than
    // the 16 GB on the box (memory it keeps for itself).
    private static double VramGb() => Math.Round(Gpu.VramTotalMb / 1024.0);
}
