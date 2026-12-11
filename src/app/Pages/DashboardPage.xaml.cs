using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using Redline.Controls;
using Redline.Localization;
using Redline.Services;
using static Redline.Native.RedlineNative;

namespace Redline.Pages;

public sealed partial class DashboardPage : Page
{
    private readonly DispatcherQueueTimer _timer;

    // History survives leaving the page and coming back, but a gap longer
    // than a few seconds starts it over, so the graph never joins samples
    // that were minutes apart.
    private const int HistorySeconds = 60;
    private static readonly Queue<double> s_usage = new(), s_temp = new(), s_power = new(), s_clock = new();
    private static DateTime s_lastSample;

    public DashboardPage()
    {
        InitializeComponent();
        _timer = DispatcherQueue.CreateTimer();
        _timer.Interval = TimeSpan.FromSeconds(1);
        _timer.Tick += async (_, _) => await RefreshAsync();
    }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        if (!Gpu.IsReady)
        {
            GpuLine.Text = Loc.Get("common.no_gpu");
            ErrorBar.Message = Loc.Format("dashboard.driver_hint", Gpu.StatusName(Gpu.InitStatus));
            ErrorBar.IsOpen = true;
            return;
        }
        string vram = Gpu.VramTotalMb > 0 ? $" · {Gpu.VramTotalMb / 1024.0:0.#} GB" : "";
        string driver = string.IsNullOrEmpty(Gpu.SoftwareVersion) ? Gpu.DriverVersion : Gpu.SoftwareVersion;
        GpuLine.Text = $"{Gpu.Name}{vram} · {Loc.Format("dashboard.driver", driver)}";
        // Scale the gauges to what this card can reach, as reported by the driver.
        UsageHistory.Maximum = 100;
        TempHistory.Maximum = Gpu.MetricRange(MetricFlags.Temp) is { } temp ? temp.Max : 110;
        PowerHistory.Maximum = Gpu.MetricRange(MetricFlags.Power) is { } power ? power.Max : 350;
        ClockHistory.Maximum = Gpu.MetricRange(MetricFlags.Clock) is { } clock && clock.Max > 0 ? clock.Max : 3500;
        foreach (var graph in new[] { UsageHistory, TempHistory, PowerHistory, ClockHistory })
            graph.Capacity = HistorySeconds;
        if (DateTime.UtcNow - s_lastSample > TimeSpan.FromSeconds(5))
            foreach (var q in new[] { s_usage, s_temp, s_power, s_clock })
                q.Clear();
        DrawHistory();
        await RefreshAsync();
        _timer.Start();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e) => _timer.Stop();

    private async Task RefreshAsync()
    {
        var m = await Task.Run(() => Gpu.ReadMetrics());
        if (m is not { } v)
            return;

        Show(v, MetricFlags.Usage, UsageText, $"{v.UsagePct:0}%");
        Show(v, MetricFlags.Temp, TempText, $"{v.TempC:0} °C");
        Show(v, MetricFlags.Power, PowerText, $"{v.BoardPowerW:0} W");
        Show(v, MetricFlags.Clock, ClockText, $"{v.ClockMhz} MHz");
        Record(v, MetricFlags.Usage, s_usage, v.UsagePct);
        Record(v, MetricFlags.Temp, s_temp, v.TempC);
        Record(v, MetricFlags.Power, s_power, v.BoardPowerW);
        Record(v, MetricFlags.Clock, s_clock, v.ClockMhz);
        s_lastSample = DateTime.UtcNow;
        DrawHistory();

        Show(v, MetricFlags.VramClock, VramClockText, $"{v.VramClockMhz} MHz");
        Show(v, MetricFlags.Hotspot, HotspotText, $"{v.HotspotC:0} °C");
        Show(v, MetricFlags.MemTemp, MemTempText, $"{v.MemTempC:0} °C");
        Show(v, MetricFlags.Fan, FanText, v.FanRpm == 0 ? Loc.Get("dashboard.fan_stopped") : $"{v.FanRpm} RPM");
        string total = Gpu.VramTotalMb > 0 ? $" / {Gpu.VramTotalMb} MB" : " MB";
        Show(v, MetricFlags.Vram, VramText, $"{v.VramUsedMb}{total}");
        Show(v, MetricFlags.Voltage, VoltageText, $"{v.VoltageMv} mV");

        TuningText.Text = Gpu.CurrentPreset() switch
        {
            Preset.PowerSaver => Loc.Get("preset.power_saver"),
            Preset.Quiet => Loc.Get("preset.quiet"),
            Preset.Balanced => Loc.Get("preset.default"),
            Preset.Turbo => Loc.Get("preset.turbo"),
            Preset.Rage => Loc.Get("preset.rage"),
            _ => Loc.Get("preset.custom"),
        };
    }

    private static void Record(Metrics m, MetricFlags flag, Queue<double> history, double value)
    {
        if (!m.Valid.HasFlag(flag))
            return;
        history.Enqueue(value);
        while (history.Count > HistorySeconds)
            history.Dequeue();
    }

    private void DrawHistory()
    {
        UsageHistory.SetValues(s_usage.ToArray());
        TempHistory.SetValues(s_temp.ToArray());
        PowerHistory.SetValues(s_power.ToArray());
        ClockHistory.SetValues(s_clock.ToArray());
    }

    private static void Show(Metrics m, MetricFlags flag, TextBlock target, string text) =>
        target.Text = m.Valid.HasFlag(flag) ? text : Loc.Get("common.na");
}
