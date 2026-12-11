using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using Redline.Localization;
using Redline.Services;
using static Redline.Native.RedlineNative;

namespace Redline.Pages;

public sealed partial class DashboardPage : Page
{
    private readonly DispatcherQueueTimer _timer;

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
        if (Gpu.MetricRange(MetricFlags.Power) is { } power)
            PowerBar.Maximum = power.Max;
        if (Gpu.MetricRange(MetricFlags.Temp) is { } temp)
            TempBar.Maximum = temp.Max;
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
        UsageBar.Value = v.UsagePct;
        Show(v, MetricFlags.Temp, TempText, $"{v.TempC:0} °C");
        TempBar.Value = v.TempC;
        Show(v, MetricFlags.Power, PowerText, $"{v.BoardPowerW:0} W");
        PowerBar.Value = v.BoardPowerW;

        Show(v, MetricFlags.Clock, ClockText, $"{v.ClockMhz} MHz");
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

    private static void Show(Metrics m, MetricFlags flag, TextBlock target, string text) =>
        target.Text = m.Valid.HasFlag(flag) ? text : Loc.Get("common.na");
}
