using Microsoft.UI.Dispatching;
using static Redline.Native.RedlineNative;

namespace Redline.Services;

// Samples the headline metrics once a second for as long as the app runs,
// so the dashboard graphs already hold the last minute when you open the
// page, even if you were on another page while a game was running.
public static class MetricsHistory
{
    public const int Seconds = 60;

    private static readonly Queue<double> s_usage = new(), s_temp = new(), s_power = new(), s_clock = new();
    private static DispatcherQueueTimer? s_timer;
    private static bool s_busy;

    public static Metrics? Latest { get; private set; }

    // Raised on the UI thread after each sample.
    public static event Action? Updated;

    public static IReadOnlyList<double> Usage => s_usage.ToArray();
    public static IReadOnlyList<double> Temp => s_temp.ToArray();
    public static IReadOnlyList<double> Power => s_power.ToArray();
    public static IReadOnlyList<double> Clock => s_clock.ToArray();

    public static void Start(DispatcherQueue queue)
    {
        if (s_timer is not null || !Gpu.IsReady)
            return;
        s_timer = queue.CreateTimer();
        s_timer.Interval = TimeSpan.FromSeconds(1);
        s_timer.Tick += async (_, _) => await SampleAsync();
        s_timer.Start();
        _ = SampleAsync();
    }

    private static async Task SampleAsync()
    {
        if (s_busy)
            return; // a slow driver call should not pile up reads
        s_busy = true;
        try
        {
            var m = await Task.Run(Gpu.ReadMetrics);
            if (m is not { } v)
                return;
            Latest = v;
            Record(v, MetricFlags.Usage, s_usage, v.UsagePct);
            Record(v, MetricFlags.Temp, s_temp, v.TempC);
            Record(v, MetricFlags.Power, s_power, v.BoardPowerW);
            Record(v, MetricFlags.Clock, s_clock, v.ClockMhz);
            Updated?.Invoke();
        }
        finally
        {
            s_busy = false;
        }
    }

    private static void Record(Metrics m, MetricFlags flag, Queue<double> history, double value)
    {
        if (!m.Valid.HasFlag(flag))
            return;
        history.Enqueue(value);
        while (history.Count > Seconds)
            history.Dequeue();
    }
}
