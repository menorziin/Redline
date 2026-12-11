using System.Runtime.InteropServices;

namespace Redline.Native;

// Mirrors src/core/include/redline/redline.h. Keep both in sync.
public static class RedlineNative
{
    private const string Dll = "redline_core.dll";

    public const int ApiVersion = 11;

    public const int RL_OK = 0;
    public const int RL_E_NOT_INITIALIZED = -1;
    public const int RL_E_BAD_GPU = -2;
    public const int RL_E_NOT_SUPPORTED = -3;
    public const int RL_E_INVALID_ARG = -4;
    public const int RL_E_BUFFER_TOO_SMALL = -5;
    public const int RL_E_IO = -6;
    public const int RL_E_PARSE = -7;

    [StructLayout(LayoutKind.Sequential)]
    public struct Range
    {
        public int Min;
        public int Max;
        public int Step;
    }

    [Flags]
    public enum MetricFlags : uint
    {
        Usage = 1 << 0,
        Clock = 1 << 1,
        VramClock = 1 << 2,
        Temp = 1 << 3,
        Hotspot = 1 << 4,
        MemTemp = 1 << 5,
        Power = 1 << 6,
        Fan = 1 << 7,
        Vram = 1 << 8,
        Voltage = 1 << 9,
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Metrics
    {
        public MetricFlags Valid;
        public double UsagePct;
        public int ClockMhz;
        public int VramClockMhz;
        public double TempC;
        public double HotspotC;
        public double MemTempC;
        public double BoardPowerW;
        public int FanRpm;
        public int VramUsedMb;
        public int VoltageMv;
    }

    public enum Preset
    {
        None = -1,
        PowerSaver = 0,
        Quiet = 1,
        Balanced = 2,
        Turbo = 3,
        Rage = 4,
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct DisplayInfo
    {
        public int Width;
        public int Height;
        public double RefreshHz;
        public int Connector;
    }

    public enum DisplayToggle
    {
        FreeSync = 0,
        Vsr = 1,
        GpuScaling = 2,
        IntegerScaling = 3,
        Hdcp = 4,
        FreeSyncColorAccuracy = 5,
        DynamicRefresh = 6,
    }

    public enum DisplayChoice
    {
        ScalingMode = 0,
        ColorDepth = 1,
        PixelFormat = 2,
    }

    public enum DisplayColor
    {
        Brightness = 0,
        Contrast = 1,
        Saturation = 2,
        Hue = 3,
        Temperature = 4,
    }

    public enum Feature
    {
        AntiLag = 0,
        Chill = 1,
        Boost = 2,
        ImageSharpening = 3,
        EnhancedSync = 4,
        Frtc = 5,
        Rsr = 6,
        Afmf = 7,
        FsrMlUpscaling = 8,
        FsrMlFrameGen = 9,
    }

    public enum Param
    {
        ChillMinFps = 0,
        ChillMaxFps = 1,
        BoostMinRes = 2,
        Sharpness = 3,
        FrtcFps = 4,
        RsrSharpness = 5,
    }

    public enum StressState
    {
        Idle = 0,
        Running = 1,
        Passed = 2,
        Failed = 3,
    }

    [Flags]
    public enum GfxFlags : uint
    {
        MinFreq = 1 << 0,
        MaxFreq = 1 << 1,
        Voltage = 1 << 2,
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct GfxInfo
    {
        public GfxFlags Valid;
        public Range MinFreq;
        public Range MaxFreq;
        public Range Voltage;
        public int MinFreqValue;
        public int MaxFreqValue;
        public int VoltageValue;
        public int MinFreqDefault;
        public int MaxFreqDefault;
        public int VoltageDefault;
    }

    [Flags]
    public enum VramFlags : uint
    {
        MaxFreq = 1 << 0,
        Timing = 1 << 1,
    }

    // Memory timing presets, with ADLX's values.
    public enum VramTiming
    {
        Default = 0,
        Fast = 1,
        Fast2 = 2,
        Automatic = 3,
        Level1 = 4,
        Level2 = 5,
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct VramInfo
    {
        public VramFlags Valid;
        public Range MaxFreq;
        public int MaxFreqValue;
        public int MaxFreqDefault;
        public VramTiming Timing;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct FanPoint
    {
        public int TempC;
        public int SpeedPct;
    }

    [DllImport(Dll)] public static extern int rl_api_version();
    [DllImport(Dll)] public static extern int rl_init();
    [DllImport(Dll)] public static extern void rl_shutdown();
    [DllImport(Dll)] public static extern IntPtr rl_status_name(int status);

    [DllImport(Dll)] public static extern int rl_gpu_count(out int count);
    [DllImport(Dll)] public static extern int rl_gpu_name(int gpu, byte[] buf, int len);
    [DllImport(Dll)] public static extern int rl_gpu_driver_version(int gpu, byte[] buf, int len);
    [DllImport(Dll)] public static extern int rl_gpu_software_version(int gpu, byte[] buf, int len);
    [DllImport(Dll)] public static extern int rl_gpu_vram_total(int gpu, out int mb);

    [DllImport(Dll)] public static extern int rl_metrics_get(int gpu, out Metrics metrics);
    [DllImport(Dll)] public static extern int rl_fps_get(out int fps);

    [DllImport(Dll)] public static extern int rl_display_count(out int count);
    [DllImport(Dll)] public static extern int rl_display_name(int display, byte[] buf, int len);
    [DllImport(Dll)] public static extern int rl_display_info_get(int display, out DisplayInfo info);
    [DllImport(Dll)] public static extern int rl_display_toggle_get(int display, DisplayToggle toggle, out int supported, out int enabled);
    [DllImport(Dll)] public static extern int rl_display_toggle_set(int display, DisplayToggle toggle, int enabled);
    [DllImport(Dll)] public static extern int rl_display_choice_get(int display, DisplayChoice choice, out int value, out uint available);
    [DllImport(Dll)] public static extern int rl_display_choice_set(int display, DisplayChoice choice, int value);
    [DllImport(Dll)] public static extern int rl_display_color_get(int display, DisplayColor color, out Range range, out int value);
    [DllImport(Dll)] public static extern int rl_display_color_set(int display, DisplayColor color, int value);

    [DllImport(Dll)] public static extern int rl_feature_get(int gpu, Feature feature, out int supported, out int enabled);
    [DllImport(Dll)] public static extern int rl_feature_set(int gpu, Feature feature, int enabled);
    [DllImport(Dll)] public static extern int rl_param_get(int gpu, Param param, out Range range, out int value);
    [DllImport(Dll)] public static extern int rl_param_set(int gpu, Param param, int value);

    [DllImport(Dll)] public static extern int rl_metric_range(int gpu, MetricFlags metric, out int min, out int max);

    [DllImport(Dll)] public static extern int rl_preset_supported(int gpu, Preset preset, out int supported);
    [DllImport(Dll)] public static extern int rl_preset_get(int gpu, out Preset preset);
    [DllImport(Dll)] public static extern int rl_preset_set(int gpu, Preset preset);

    [DllImport(Dll)] public static extern int rl_power_limit_range(int gpu, out Range range);
    [DllImport(Dll)] public static extern int rl_power_limit_get(int gpu, out int value);
    [DllImport(Dll)] public static extern int rl_power_limit_set(int gpu, int value);

    [DllImport(Dll)] public static extern int rl_gfx_info_get(int gpu, out GfxInfo info);
    [DllImport(Dll)] public static extern int rl_gfx_set(int gpu, GfxFlags mask, int minFreq, int maxFreq, int voltage);
    [DllImport(Dll)] public static extern int rl_vram_info_get(int gpu, out VramInfo info);
    [DllImport(Dll)] public static extern int rl_vram_timings_get(int gpu, [Out] int[] timings, int capacity, out int count);
    [DllImport(Dll)] public static extern int rl_vram_set(int gpu, VramFlags mask, int maxFreq, int timing);

    [DllImport(Dll)] public static extern int rl_fan_ranges(int gpu, out Range speedPct, out Range tempC);
    [DllImport(Dll)] public static extern int rl_fan_curve_get(int gpu, [Out] FanPoint[] points, int capacity, out int count);
    [DllImport(Dll)] public static extern int rl_fan_curve_set(int gpu, FanPoint[] points, int count);
    [DllImport(Dll)] public static extern int rl_fan_zero_rpm_supported(int gpu, out int supported);
    [DllImport(Dll)] public static extern int rl_fan_zero_rpm_get(int gpu, out int enabled);
    [DllImport(Dll)] public static extern int rl_fan_zero_rpm_set(int gpu, int enabled);

    [DllImport(Dll)] public static extern int rl_tuning_is_factory(int gpu, out int factory);
    [DllImport(Dll)] public static extern int rl_tuning_reset(int gpu);

    [DllImport(Dll)] public static extern int rl_stress_supported(int gpu, out int supported);
    [DllImport(Dll)] public static extern int rl_stress_start(int gpu, int seconds);
    [DllImport(Dll)] public static extern int rl_stress_state_get(out StressState state);

    [DllImport(Dll, CharSet = CharSet.Unicode)] public static extern int rl_profile_apply(string path);
    [DllImport(Dll, CharSet = CharSet.Unicode)] public static extern int rl_profile_validate(string path);

    [DllImport(Dll, CharSet = CharSet.Unicode)] public static extern int rl_log_open(string path, [MarshalAs(UnmanagedType.LPUTF8Str)] string component);
    [DllImport(Dll)] public static extern void rl_log_write(int level, [MarshalAs(UnmanagedType.LPUTF8Str)] string message);

    public enum StructId
    {
        Range = 0,
        Metrics = 1,
        FanPoint = 2,
        GfxInfo = 3,
        DisplayInfo = 4,
        VramInfo = 5,
    }

    [DllImport(Dll)] public static extern int rl_struct_layout(StructId which, out int size, out uint offsetHash);

    [DllImport(Dll)] public static extern int rl_report(byte[]? buf, int len, out int needed);
}
