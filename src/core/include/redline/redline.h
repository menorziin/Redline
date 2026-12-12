/*
 * Redline core C API.
 *
 * Shared by the tray service (C++) and the app (C# via P/Invoke), so it
 * only uses plain C types. Every function returns an rl_status: 0 on
 * success, a negative Redline error or a positive ADLX_RESULT otherwise.
 * The API is not reentrant across threads; callers serialize access.
 */
#ifndef REDLINE_H
#define REDLINE_H

#include <stdint.h>

#ifdef __cplusplus
extern "C" {
#endif

#if defined(REDLINE_BUILD_DLL)
#define RL_API __declspec(dllexport)
#else
#define RL_API __declspec(dllimport)
#endif

#define RL_API_VERSION 12

typedef int32_t rl_status;

enum {
    RL_OK = 0,
    RL_E_NOT_INITIALIZED = -1,
    RL_E_BAD_GPU = -2,
    RL_E_NOT_SUPPORTED = -3,
    RL_E_INVALID_ARG = -4,
    RL_E_BUFFER_TOO_SMALL = -5,
    RL_E_IO = -6,
    RL_E_PARSE = -7,
};

typedef struct rl_range {
    int32_t min;
    int32_t max;
    int32_t step;
} rl_range;

/* Bits of rl_metrics.valid telling which fields were filled. */
enum {
    RL_METRIC_USAGE = 1 << 0,
    RL_METRIC_CLOCK = 1 << 1,
    RL_METRIC_VRAM_CLOCK = 1 << 2,
    RL_METRIC_TEMP = 1 << 3,
    RL_METRIC_HOTSPOT = 1 << 4,
    RL_METRIC_MEM_TEMP = 1 << 5,
    RL_METRIC_POWER = 1 << 6,
    RL_METRIC_FAN = 1 << 7,
    RL_METRIC_VRAM = 1 << 8,
    RL_METRIC_VOLTAGE = 1 << 9,
};

typedef struct rl_metrics {
    uint32_t valid;
    double usage_pct;
    int32_t clock_mhz;
    int32_t vram_clock_mhz;
    double temp_c;
    double hotspot_c;
    double mem_temp_c;
    double board_power_w;
    int32_t fan_rpm;
    int32_t vram_used_mb;
    int32_t voltage_mv;
} rl_metrics;

typedef enum rl_preset {
    RL_PRESET_NONE = -1, /* manual or unknown */
    RL_PRESET_POWER_SAVER = 0,
    RL_PRESET_QUIET = 1,
    RL_PRESET_BALANCED = 2,
    RL_PRESET_TURBO = 3,
    RL_PRESET_RAGE = 4,
} rl_preset;

/* Bits of rl_gfx_info.valid and the mask of rl_gfx_set. */
enum {
    RL_GFX_MIN_FREQ = 1 << 0,
    RL_GFX_MAX_FREQ = 1 << 1,
    RL_GFX_VOLTAGE = 1 << 2,
};

/* Manual GPU clock/voltage tuning. Each control is independent: some
 * GPUs expose only part of them. Defaults are 0 when unknown. */
typedef struct rl_gfx_info {
    uint32_t valid;
    rl_range min_freq;
    rl_range max_freq;
    rl_range voltage;
    int32_t min_freq_value;
    int32_t max_freq_value;
    int32_t voltage_value;
    int32_t min_freq_default;
    int32_t max_freq_default;
    int32_t voltage_default;
} rl_gfx_info;

/* Bits of rl_vram_info.valid and the mask of rl_vram_set. */
enum {
    RL_VRAM_MAX_FREQ = 1 << 0,
    RL_VRAM_TIMING = 1 << 1,
};

/* Memory timing presets; the values are ADLX's. Which ones a GPU offers
 * comes from rl_vram_timings_get. */
typedef enum rl_vram_timing {
    RL_VRAM_TIMING_DEFAULT = 0,
    RL_VRAM_TIMING_FAST = 1,
    RL_VRAM_TIMING_FAST_2 = 2,
    RL_VRAM_TIMING_AUTOMATIC = 3,
    RL_VRAM_TIMING_LEVEL_1 = 4,
    RL_VRAM_TIMING_LEVEL_2 = 5,
} rl_vram_timing;

/* Manual VRAM tuning (newer GPUs): the highest memory clock and the
 * memory timing preset. max_freq_default is 0 when the driver does not
 * report it. */
typedef struct rl_vram_info {
    uint32_t valid;
    rl_range max_freq;
    int32_t max_freq_value;
    int32_t max_freq_default;
    int32_t timing;
} rl_vram_info;

typedef struct rl_fan_point {
    int32_t temp_c;
    int32_t speed_pct;
} rl_fan_point;

/* Global graphics features (Adrenalin's Graphics tab). */
typedef enum rl_feature {
    RL_FEATURE_ANTI_LAG = 0,
    RL_FEATURE_CHILL = 1,
    RL_FEATURE_BOOST = 2,
    RL_FEATURE_IMAGE_SHARPENING = 3,
    RL_FEATURE_ENHANCED_SYNC = 4,
    RL_FEATURE_FRTC = 5,
    RL_FEATURE_RSR = 6,
    RL_FEATURE_AFMF = 7,
    RL_FEATURE_FSR_ML_UPSCALING = 8, /* driver upgrade of FSR 3.1+ to ML upscaling */
    RL_FEATURE_FSR_ML_FRAMEGEN = 9,  /* driver upgrade of FSR 3.1.4+ to ML frame generation */
    RL_FEATURE_COUNT
} rl_feature;

/* Numeric settings that belong to a feature. */
typedef enum rl_param {
    RL_PARAM_CHILL_MIN_FPS = 0,
    RL_PARAM_CHILL_MAX_FPS = 1,
    RL_PARAM_BOOST_MIN_RES = 2,  /* percent of the output resolution */
    RL_PARAM_SHARPNESS = 3,      /* Image Sharpening */
    RL_PARAM_FRTC_FPS = 4,
    RL_PARAM_RSR_SHARPNESS = 5,
    RL_PARAM_COUNT
} rl_param;

/* Displays (Adrenalin's Display tab). Indexes follow the driver's display
 * list and can change when monitors are plugged in or out. */
typedef struct rl_display_info {
    int32_t width;     /* native resolution */
    int32_t height;
    double refresh_hz; /* current refresh rate */
    int32_t connector; /* ADLX_DISPLAY_CONNECTOR_TYPE */
} rl_display_info;

typedef enum rl_display_toggle {
    RL_DISPLAY_FREESYNC = 0,
    RL_DISPLAY_VSR = 1,
    RL_DISPLAY_GPU_SCALING = 2,
    RL_DISPLAY_INTEGER_SCALING = 3,
    RL_DISPLAY_HDCP = 4,
    RL_DISPLAY_FREESYNC_COLOR_ACCURACY = 5,
    RL_DISPLAY_DYNAMIC_REFRESH = 6,
} rl_display_toggle;

/* Settings with a fixed list of values. The values are the ADLX enums:
 * scaling mode = ADLX_SCALE_MODE, color depth = ADLX_COLOR_DEPTH,
 * pixel format = ADLX_PIXEL_FORMAT. */
typedef enum rl_display_choice {
    RL_DISPLAY_SCALING_MODE = 0,
    RL_DISPLAY_COLOR_DEPTH = 1,
    RL_DISPLAY_PIXEL_FORMAT = 2,
} rl_display_choice;

typedef enum rl_display_color {
    RL_COLOR_BRIGHTNESS = 0,
    RL_COLOR_CONTRAST = 1,
    RL_COLOR_SATURATION = 2,
    RL_COLOR_HUE = 3,
    RL_COLOR_TEMPERATURE = 4,
} rl_display_color;

/* Lifetime */
RL_API int32_t rl_api_version(void);
RL_API rl_status rl_init(void);
RL_API void rl_shutdown(void);
/* Name of a status code, for logs. Never NULL. */
RL_API const char* rl_status_name(rl_status status);

/* GPUs. Strings are UTF-8 and always NUL-terminated when RL_OK. */
RL_API rl_status rl_gpu_count(int32_t* count);
RL_API rl_status rl_gpu_name(int32_t gpu, char* buf, int32_t len);
RL_API rl_status rl_gpu_driver_version(int32_t gpu, char* buf, int32_t len);
/* Driver package version, e.g. "26.11.2". */
RL_API rl_status rl_gpu_software_version(int32_t gpu, char* buf, int32_t len);
RL_API rl_status rl_gpu_vram_total(int32_t gpu, int32_t* mb);

/* Live metrics */
RL_API rl_status rl_metrics_get(int32_t gpu, rl_metrics* out);

/* Frames per second of the game in front, as the driver measures it.
 * AMD documents it for 3D applications in exclusive fullscreen; with
 * nothing to measure it returns RL_E_NOT_SUPPORTED. */
RL_API rl_status rl_fps_get(int32_t* fps);

/* Displays. Settings are stored by the driver and persist. */
RL_API rl_status rl_display_count(int32_t* count);
RL_API rl_status rl_display_name(int32_t display, char* buf, int32_t len);
RL_API rl_status rl_display_info_get(int32_t display, rl_display_info* info);
RL_API rl_status rl_display_toggle_get(int32_t display, rl_display_toggle toggle, int32_t* supported, int32_t* enabled);
RL_API rl_status rl_display_toggle_set(int32_t display, rl_display_toggle toggle, int32_t enabled);
/* available: bit n set when value n is supported by this display. */
RL_API rl_status rl_display_choice_get(int32_t display, rl_display_choice choice, int32_t* value, uint32_t* available);
RL_API rl_status rl_display_choice_set(int32_t display, rl_display_choice choice, int32_t value);
RL_API rl_status rl_display_color_get(int32_t display, rl_display_color color, rl_range* range, int32_t* value);
RL_API rl_status rl_display_color_set(int32_t display, rl_display_color color, int32_t value);

/* Graphics features. Settings are stored by the driver and persist. */
RL_API rl_status rl_feature_get(int32_t gpu, rl_feature feature, int32_t* supported, int32_t* enabled);
RL_API rl_status rl_feature_set(int32_t gpu, rl_feature feature, int32_t enabled);
RL_API rl_status rl_param_get(int32_t gpu, rl_param param, rl_range* range, int32_t* value);
RL_API rl_status rl_param_set(int32_t gpu, rl_param param, int32_t value);

/* Range the driver reports for a metric (one RL_METRIC_* bit), for
 * scaling gauges: board power in W, temperatures in C, and so on. */
RL_API rl_status rl_metric_range(int32_t gpu, uint32_t metric, int32_t* min, int32_t* max);

/* Tuning: presets */
RL_API rl_status rl_preset_supported(int32_t gpu, rl_preset preset, int32_t* supported);
RL_API rl_status rl_preset_get(int32_t gpu, rl_preset* preset);
RL_API rl_status rl_preset_set(int32_t gpu, rl_preset preset);

/* Tuning: power limit (percent offset) */
RL_API rl_status rl_power_limit_range(int32_t gpu, rl_range* range);
RL_API rl_status rl_power_limit_get(int32_t gpu, int32_t* value);
RL_API rl_status rl_power_limit_set(int32_t gpu, int32_t value);

/* Tuning: GPU clock (MHz) and voltage (mV) */
RL_API rl_status rl_gfx_info_get(int32_t gpu, rl_gfx_info* info);
/* Only the controls whose bit is in mask are written. */
RL_API rl_status rl_gfx_set(int32_t gpu, uint32_t mask, int32_t min_freq, int32_t max_freq, int32_t voltage);

RL_API rl_status rl_vram_info_get(int32_t gpu, rl_vram_info* info);
/* The timing presets this GPU offers (rl_vram_timing values). */
RL_API rl_status rl_vram_timings_get(int32_t gpu, int32_t* timings, int32_t capacity, int32_t* count);
RL_API rl_status rl_vram_set(int32_t gpu, uint32_t mask, int32_t max_freq, int32_t timing);

/* Tuning: fans */
RL_API rl_status rl_fan_ranges(int32_t gpu, rl_range* speed_pct, rl_range* temp_c);
RL_API rl_status rl_fan_curve_get(int32_t gpu, rl_fan_point* points, int32_t capacity, int32_t* count);
RL_API rl_status rl_fan_curve_set(int32_t gpu, const rl_fan_point* points, int32_t count);
RL_API rl_status rl_fan_zero_rpm_supported(int32_t gpu, int32_t* supported);
RL_API rl_status rl_fan_zero_rpm_get(int32_t gpu, int32_t* enabled);
RL_API rl_status rl_fan_zero_rpm_set(int32_t gpu, int32_t enabled);
/*
 * Fan hysteresis (profile fan.hysteresis): the driver has none, so
 * redline-service calls rl_fan_control_tick about once a second with the
 * profile path, and rl_fan_control_stop before it exits to put the user's
 * curve back. *active is 1 while the profile asks for hysteresis.
 */
RL_API rl_status rl_fan_control_tick(const wchar_t* profile_path, int32_t* active);
RL_API rl_status rl_fan_control_stop(void);

/* Tuning: factory state */
RL_API rl_status rl_tuning_is_factory(int32_t gpu, int32_t* factory);
RL_API rl_status rl_tuning_reset(int32_t gpu);

/*
 * Stress test built into the driver (the one Adrenalin uses). It runs
 * asynchronously and cannot be stopped once started.
 */
typedef enum rl_stress_state {
    RL_STRESS_IDLE = 0,
    RL_STRESS_RUNNING = 1,
    RL_STRESS_PASSED = 2,
    RL_STRESS_FAILED = 3,
} rl_stress_state;

RL_API rl_status rl_stress_supported(int32_t gpu, int32_t* supported);
RL_API rl_status rl_stress_start(int32_t gpu, int32_t seconds);
RL_API rl_status rl_stress_state_get(rl_stress_state* state);

/*
 * Profiles: JSON files written by the app (see docs/PROFILE.md).
 * rl_profile_apply applies every section present in the file and skips
 * the rest. rl_profile_needs_reapply reports whether the GPU drifted
 * back to factory settings while the profile expects custom tuning,
 * which is what happens after a driver timeout or a reboot.
 */
RL_API rl_status rl_profile_apply(const wchar_t* path);
RL_API rl_status rl_profile_needs_reapply(const wchar_t* path, int32_t* needed);
/* Whether the service should apply the profile when it starts. */
/* Parses a profile without touching the driver. */
RL_API rl_status rl_profile_validate(const wchar_t* path);
RL_API rl_status rl_profile_apply_on_startup(const wchar_t* path, int32_t* enabled);

/*
 * Logging. Each process opens its own file (the app and the service write
 * to separate logs). The core logs initialization and every call that
 * changes driver state; callers can add their own lines.
 */
enum {
    RL_LOG_INFO = 0,
    RL_LOG_WARN = 1,
    RL_LOG_ERROR = 2,
};

RL_API rl_status rl_log_open(const wchar_t* path, const char* component);
RL_API void rl_log_write(int32_t level, const char* message);

/*
 * Layout of the structs in this header as the core was compiled, so
 * callers in other languages can check their declarations match: size
 * and a hash of the field offsets in declaration order. Works without a
 * GPU or driver.
 */
typedef enum rl_struct_id {
    RL_STRUCT_RANGE = 0,
    RL_STRUCT_METRICS = 1,
    RL_STRUCT_FAN_POINT = 2,
    RL_STRUCT_GFX_INFO = 3,
    RL_STRUCT_DISPLAY_INFO = 4,
    RL_STRUCT_VRAM_INFO = 5,
} rl_struct_id;

RL_API rl_status rl_struct_layout(rl_struct_id which, int32_t* size, uint32_t* offset_hash);

/* Human-readable capability report (same text as redline-probe). */
RL_API rl_status rl_report(char* buf, int32_t len, int32_t* needed);

#ifdef __cplusplus
}
#endif

#endif /* REDLINE_H */
