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
    public DashboardPage()
    {
        InitializeComponent();
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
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
            graph.Capacity = MetricsHistory.Seconds;
        TempHistory.MinSpan = 10;    // °C
        PowerHistory.MinSpan = 40;   // W
        ClockHistory.MinSpan = 300;  // MHz
        MetricsHistory.Start(DispatcherQueue);
        MetricsHistory.Updated += Refresh;
        Refresh();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e) => MetricsHistory.Updated -= Refresh;

    private void Refresh()
    {
        if (MetricsHistory.Latest is not { } v)
            return;

        Show(v, MetricFlags.Usage, UsageText, $"{v.UsagePct:0}%");
        Show(v, MetricFlags.Temp, TempText, $"{v.TempC:0} °C");
        Show(v, MetricFlags.Power, PowerText, $"{v.BoardPowerW:0} W");
        Show(v, MetricFlags.Clock, ClockText, $"{v.ClockMhz} MHz");
        UsageHistory.SetValues(MetricsHistory.Usage);
        TempHistory.SetValues(MetricsHistory.Temp);
        PowerHistory.SetValues(MetricsHistory.Power);
        ClockHistory.SetValues(MetricsHistory.Clock);

        Show(v, MetricFlags.VramClock, VramClockText, $"{v.VramClockMhz} MHz");
        Show(v, MetricFlags.Hotspot, HotspotText, $"{v.HotspotC:0} °C");
        // Not from the GPU: the helper reads it through PawnIO. When there's
        // nothing, the tooltip says where to turn it on.
        double? cpuTemp = FrametimeHelper.CpuTemperature();
        CpuTempText.Text = cpuTemp is { } c ? $"{c:0} °C" : "—";
        ToolTipService.SetToolTip(CpuTempPanel, cpuTemp is null ? Loc.Get("dashboard.cpu_temp.unavailable") : null);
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

    private static void Show(Metrics m, MetricFlags flag, TextBlock target, string text) =>
        target.Text = m.Valid.HasFlag(flag) ? text : Loc.Get("common.na");
}
