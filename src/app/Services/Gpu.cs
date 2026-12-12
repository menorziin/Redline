using System.Runtime.InteropServices;
using System.Text;
using Redline.Native;
using static Redline.Native.RedlineNative;

namespace Redline.Services;

// Message is a short, translated explanation of the status; the screen
// shows it under a title that already says what failed. The action is
// kept for the log.
public sealed class RedlineException(int status, string action)
    : Exception(Gpu.DescribeStatus(status))
{
    public int Status { get; } = status;
    public string Action { get; } = action;
}

public readonly record struct IntRange(int Min, int Max, int Step)
{
    internal static IntRange From(RedlineNative.Range r) => new(r.Min, r.Max, Math.Max(r.Step, 1));
    public bool IsValid => Max > Min;
}

public readonly record struct FeatureState(bool Supported, bool Enabled, int Status);

public readonly record struct FanCurvePoint(int TempC, int SpeedPct);

// Thin, thread-safe wrapper over redline_core.dll for the selected GPU.
// The native API is not reentrant, so every call goes through one lock.
public static class Gpu
{
    private static readonly object Lock = new();

    public static bool IsReady { get; private set; }
    public static int InitStatus { get; private set; } = RL_E_NOT_INITIALIZED;
    public static int Index { get; private set; }
    public static string Name { get; private set; } = "";
    public static string DriverVersion { get; private set; } = "";
    public static string SoftwareVersion { get; private set; } = "";
    public static int VramTotalMb { get; private set; }

    public static bool Initialize()
    {
        lock (Lock)
        {
            try
            {
                if (rl_api_version() != ApiVersion)
                {
                    InitStatus = RL_E_NOT_SUPPORTED;
                    return false;
                }
                if (!LayoutsMatch())
                {
                    InitStatus = RL_E_NOT_SUPPORTED;
                    Log.Error("redline_core.dll struct layouts do not match the app; refusing to talk to the driver");
                    return false;
                }
                InitStatus = rl_init();
                _sessionMonitors = GetSystemMetrics(SmCMonitors);
            }
            catch (DllNotFoundException)
            {
                InitStatus = RL_E_NOT_INITIALIZED;
                return false;
            }
            if (InitStatus != RL_OK)
                return false;

            rl_gpu_count(out int count);
            if (count <= 0)
            {
                InitStatus = RL_E_BAD_GPU;
                return false;
            }
            Index = 0;
            Name = ReadString((b, l) => rl_gpu_name(Index, b, l));
            DriverVersion = ReadString((b, l) => rl_gpu_driver_version(Index, b, l));
            SoftwareVersion = ReadString((b, l) => rl_gpu_software_version(Index, b, l));
            if (rl_gpu_vram_total(Index, out int vram) == RL_OK)
                VramTotalMb = vram;
            IsReady = true;
            return true;
        }
    }

    // A mismatch means the app and the DLL come from different builds;
    // reading structs through it would return garbage.
    private static bool LayoutsMatch()
    {
        (StructId Id, Type Type)[] structs =
        [
            (StructId.Range, typeof(RedlineNative.Range)),
            (StructId.Metrics, typeof(Metrics)),
            (StructId.FanPoint, typeof(FanPoint)),
            (StructId.GfxInfo, typeof(GfxInfo)),
            (StructId.DisplayInfo, typeof(DisplayInfo)),
            (StructId.VramInfo, typeof(VramInfo)),
        ];
        foreach (var (id, type) in structs)
        {
            if (rl_struct_layout(id, out int size, out _) != RL_OK || size != Marshal.SizeOf(type))
                return false;
        }
        return true;
    }

    // The driver keeps the monitor list it saw when the session started, so
    // a monitor turned on or off later only shows after a fresh session.
    // Windows does notice, so its count tells when one is needed.
    private static int _sessionMonitors;

    public static bool MonitorsChanged => GetSystemMetrics(SmCMonitors) != _sessionMonitors;

    private const int SmCMonitors = 80;

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    // Starts over with a fresh driver session, as reopening the app would.
    public static bool Restart()
    {
        lock (Lock)
        {
            if (IsReady)
                rl_shutdown();
            IsReady = false;
            Log.Info("restarting the driver session");
            return Initialize();
        }
    }

    public static void Shutdown()
    {
        lock (Lock)
        {
            if (IsReady)
                rl_shutdown();
            IsReady = false;
        }
    }

    public static string DescribeStatus(int status)
    {
        string? key = status switch
        {
            RL_E_NOT_INITIALIZED => "error.not_initialized",
            RL_E_BAD_GPU => "error.bad_gpu",
            RL_E_NOT_SUPPORTED => "error.not_supported",
            RL_E_INVALID_ARG or 4 => "error.invalid_value", // 4 = ADLX_INVALID_ARGS
            RL_E_IO => "error.io",
            RL_E_PARSE => "error.parse",
            13 => "error.busy",   // ADLX_PENDING_OPERATION
            14 => "error.gpu_inactive",
            18 => "error.reset_needed", // ADLX_RESET_NEEDED
            _ => null,
        };
        return key is null
            ? Localization.Loc.Format("error.driver", StatusName(status))
            : Localization.Loc.Get(key) + " (" + StatusName(status) + ")";
    }

    public static string StatusName(int status)
    {
        try
        {
            return Marshal.PtrToStringUTF8(rl_status_name(status)) ?? status.ToString();
        }
        catch (DllNotFoundException)
        {
            return status.ToString();
        }
    }

    // The driver's frame rate of the game in front, if it has one.
    public static int? Fps()
    {
        lock (Lock)
            return IsReady && rl_fps_get(out int fps) == RL_OK ? fps : null;
    }

    public static Metrics? ReadMetrics()
    {
        lock (Lock)
            return IsReady && rl_metrics_get(Index, out var m) == RL_OK ? m : null;
    }

    public readonly record struct DisplayChoiceState(int Value, uint Available, int Status);

    public static int DisplayCount()
    {
        lock (Lock)
            return IsReady && rl_display_count(out int n) == RL_OK ? n : 0;
    }

    public static string DisplayName(int display)
    {
        lock (Lock)
            return IsReady ? ReadString((b, l) => rl_display_name(display, b, l)) : "";
    }

    public static DisplayInfo? GetDisplayInfo(int display)
    {
        lock (Lock)
            return IsReady && rl_display_info_get(display, out var info) == RL_OK ? info : null;
    }

    public static FeatureState GetDisplayToggle(int display, DisplayToggle toggle)
    {
        lock (Lock)
        {
            if (!IsReady)
                return new FeatureState(false, false, RL_E_NOT_INITIALIZED);
            int st = rl_display_toggle_get(display, toggle, out int s, out int e);
            return new FeatureState(st == RL_OK && s != 0, st == RL_OK && e != 0, st);
        }
    }

    public static void SetDisplayToggle(int display, DisplayToggle toggle, bool enabled) =>
        Check(() => rl_display_toggle_set(display, toggle, enabled ? 1 : 0), "Changing the display setting");

    public static DisplayChoiceState GetDisplayChoice(int display, DisplayChoice choice)
    {
        lock (Lock)
        {
            if (!IsReady)
                return new DisplayChoiceState(0, 0, RL_E_NOT_INITIALIZED);
            int st = rl_display_choice_get(display, choice, out int v, out uint available);
            return new DisplayChoiceState(v, available, st);
        }
    }

    public static void SetDisplayChoice(int display, DisplayChoice choice, int value) =>
        Check(() => rl_display_choice_set(display, choice, value), "Changing the display setting");

    public static (IntRange Range, int Value)? GetDisplayColor(int display, DisplayColor color)
    {
        lock (Lock)
            return IsReady && rl_display_color_get(display, color, out var r, out int v) == RL_OK && r.Max > r.Min
                ? (IntRange.From(r), v)
                : null;
    }

    public static void SetDisplayColor(int display, DisplayColor color, int value) =>
        Check(() => rl_display_color_set(display, color, value), "Changing the display color");

    public static FeatureState GetFeature(Feature feature)
    {
        lock (Lock)
        {
            if (!IsReady)
                return new FeatureState(false, false, RL_E_NOT_INITIALIZED);
            int st = rl_feature_get(Index, feature, out int s, out int e);
            return new FeatureState(st == RL_OK && s != 0, st == RL_OK && e != 0, st);
        }
    }

    public static void SetFeature(Feature feature, bool enabled) =>
        Check(() => rl_feature_set(Index, feature, enabled ? 1 : 0), "Changing the setting");

    public static (IntRange Range, int Value)? GetParam(Param param)
    {
        lock (Lock)
        {
            if (!IsReady || rl_param_get(Index, param, out var r, out int v) != RL_OK)
                return null;
            return (IntRange.From(r), v);
        }
    }

    public static void SetParam(Param param, int value) =>
        Check(() => rl_param_set(Index, param, value), "Changing the setting");

    public static (int Min, int Max)? MetricRange(MetricFlags metric)
    {
        lock (Lock)
            return IsReady && rl_metric_range(Index, metric, out int lo, out int hi) == RL_OK && hi > lo ? (lo, hi) : null;
    }

    public static bool IsPresetSupported(Preset preset)
    {
        lock (Lock)
            return IsReady && rl_preset_supported(Index, preset, out int s) == RL_OK && s != 0;
    }

    public static Preset CurrentPreset()
    {
        lock (Lock)
            return IsReady && rl_preset_get(Index, out var p) == RL_OK ? p : Preset.None;
    }

    public static IntRange? PowerLimitRange()
    {
        lock (Lock)
            return IsReady && rl_power_limit_range(Index, out var r) == RL_OK ? IntRange.From(r) : null;
    }

    public static int? PowerLimit()
    {
        lock (Lock)
            return IsReady && rl_power_limit_get(Index, out int v) == RL_OK ? v : null;
    }

    public static GfxInfo? Gfx()
    {
        lock (Lock)
            return IsReady && rl_gfx_info_get(Index, out var info) == RL_OK ? info : null;
    }

    public static VramInfo? Vram()
    {
        lock (Lock)
            return IsReady && rl_vram_info_get(Index, out var info) == RL_OK ? info : null;
    }

    public static IReadOnlyList<VramTiming> VramTimings()
    {
        lock (Lock)
        {
            if (!IsReady)
                return [];
            var buf = new int[8];
            if (rl_vram_timings_get(Index, buf, buf.Length, out int count) != RL_OK)
                return [];
            return buf.Take(count).Select(t => (VramTiming)t).ToList();
        }
    }

    public static (IntRange Speed, IntRange Temp)? FanRanges()
    {
        lock (Lock)
            return IsReady && rl_fan_ranges(Index, out var s, out var t) == RL_OK
                ? (IntRange.From(s), IntRange.From(t))
                : null;
    }

    public static IReadOnlyList<FanCurvePoint>? FanCurve()
    {
        lock (Lock)
        {
            if (!IsReady)
                return null;
            var buf = new FanPoint[16];
            if (rl_fan_curve_get(Index, buf, buf.Length, out int count) != RL_OK)
                return null;
            return buf.Take(count).Select(p => new FanCurvePoint(p.TempC, p.SpeedPct)).ToList();
        }
    }

    public static bool? ZeroRpm()
    {
        lock (Lock)
        {
            if (!IsReady || rl_fan_zero_rpm_supported(Index, out int s) != RL_OK || s == 0)
                return null;
            return rl_fan_zero_rpm_get(Index, out int e) == RL_OK ? e != 0 : null;
        }
    }

    public static bool IsStressTestSupported()
    {
        lock (Lock)
            return IsReady && rl_stress_supported(Index, out int s) == RL_OK && s != 0;
    }


    public static void ApplyProfile(string path) => Check(() => rl_profile_apply(path), "Applying the profile");

    // Factory values alone leave the driver in manual mode, which reads as
    // "Custom"; AMD Software's reset also selects the Default preset.
    public static void ResetTuning()
    {
        Check(() => rl_tuning_reset(Index), "Resetting tuning");
        lock (Lock)
            rl_preset_set(Index, Preset.Balanced); // not on every GPU; values are already stock
    }

    public static string Report()
    {
        lock (Lock)
        {
            if (!IsReady || rl_report(null, 0, out int needed) != RL_OK || needed <= 0)
                return "";
            var buf = new byte[needed];
            return rl_report(buf, buf.Length, out _) == RL_OK ? Utf8(buf) : "";
        }
    }

    private static void Check(Func<int> call, string action)
    {
        int st;
        lock (Lock)
            st = IsReady ? call() : RL_E_NOT_INITIALIZED;
        if (st != RL_OK)
        {
            Log.Warn($"{action}: {StatusName(st)}");
            throw new RedlineException(st, action);
        }
    }

    private static string ReadString(Func<byte[], int, int> call)
    {
        var buf = new byte[256];
        return call(buf, buf.Length) == RL_OK ? Utf8(buf) : "";
    }

    private static string Utf8(byte[] buf)
    {
        int len = Array.IndexOf(buf, (byte)0);
        return Encoding.UTF8.GetString(buf, 0, len < 0 ? buf.Length : len);
    }
}
