using System.Text.Json;
using System.Text.Json.Serialization;

namespace Redline.Services;

// App preferences (settings.json next to profile.json). Read once at
// startup; the service reads the language, game notices and overlay from here too.
public sealed class AppSettings
{
    // "system" or a language tag from Loc.Languages.
    [JsonPropertyName("language")] public string Language { get; set; } = "system";

    // Read by the service: show the FSR 4 notice when a game starts.
    [JsonPropertyName("game_notifications")] public bool GameNotifications { get; set; } = true;
    // The user turned on the frame time helper (FrametimeHelper).
    [JsonPropertyName("frametime_enabled")] public bool FrametimeEnabled { get; set; }

    // Read by the service, which draws the overlay. Metrics are names joined
    // by commas, in the service's terms (overlay.cpp).
    [JsonPropertyName("overlay_enabled")] public bool OverlayEnabled { get; set; }
    // "off", "games" (while a game fills the screen) or "always". Missing in
    // settings from before the mode existed: then overlay_enabled means
    // "games".
    [JsonPropertyName("overlay_mode")] public string? OverlayMode { get; set; }
    [JsonPropertyName("overlay_position")] public string OverlayPosition { get; set; } = "top_left";
    // "vertical" (a list) or "horizontal" (one line across).
    [JsonPropertyName("overlay_layout")] public string OverlayLayout { get; set; } = "vertical";
    // Size in % on top of the monitor's scaling (70 to 160), and opacity of
    // the whole box in % (30 to 100); the service keeps both in range.
    [JsonPropertyName("overlay_scale")] public int OverlayScale { get; set; } = 100;
    [JsonPropertyName("overlay_opacity")] public int OverlayOpacity { get; set; } = 85;
    // Where the main window was left, in physical pixels; null until it
    // has been closed once.
    [JsonPropertyName("window_x")] public int? WindowX { get; set; }
    [JsonPropertyName("window_y")] public int? WindowY { get; set; }
    [JsonPropertyName("window_width")] public int? WindowWidth { get; set; }
    [JsonPropertyName("window_height")] public int? WindowHeight { get; set; }

    [JsonPropertyName("overlay_metrics")] public string OverlayMetrics { get; set; } = "fps,gpu_usage,gpu_temp,vram,cpu_usage,ram";

    // Win32 hotkey: always Ctrl+Alt (MOD_CONTROL | MOD_ALT) plus a
    // virtual-key code the user picks. Ctrl+Alt+F by default ("FPS"): F
    // types nothing with AltGr on the common layouts, unlike O, which is
    // "ó" on US-International and Polish.
    public const int HotkeyMods = 2 | 1;
    public const int DefaultHotkeyKey = 0x46;
    [JsonPropertyName("overlay_hotkey_mods")] public int OverlayHotkeyMods { get; set; } = HotkeyMods;
    [JsonPropertyName("overlay_hotkey_key")] public int OverlayHotkeyKey { get; set; } = DefaultHotkeyKey;
    // The quick panel's key, also with Ctrl+Alt (the service's main.cpp).
    public const int DefaultPanelHotkeyKey = 0x52; // R
    [JsonPropertyName("panel_hotkey_key")] public int PanelHotkeyKey { get; set; } = DefaultPanelHotkeyKey;

    // Updates: look for a new release when the app opens, at most once a day.
    [JsonPropertyName("update_check")] public bool UpdateCheck { get; set; } = true;
    [JsonPropertyName("last_update_check")] public DateTime? LastUpdateCheck { get; set; }

    // The last stress test that finished (Tuning page): passed or failed,
    // how long it ran, when (UTC), and the voltage and maximum clock offsets
    // the GPU had then. Null until a test has finished.
    [JsonPropertyName("last_stress_passed")] public bool? LastStressPassed { get; set; }
    [JsonPropertyName("last_stress_minutes")] public int? LastStressMinutes { get; set; }
    [JsonPropertyName("last_stress_at")] public DateTime? LastStressAt { get; set; }
    [JsonPropertyName("last_stress_voltage_mv")] public int? LastStressVoltageMv { get; set; }
    [JsonPropertyName("last_stress_freq_mhz")] public int? LastStressFreqMhz { get; set; }

    private static string FilePath => Path.Combine(ProfileStore.DataDir, "settings.json");

    public static AppSettings Current { get; private set; } = new();

    public static void Load()
    {
        try
        {
            if (File.Exists(FilePath))
                Current = JsonSerializer.Deserialize(File.ReadAllText(FilePath), SettingsJsonContext.Default.AppSettings) ?? new();
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            Current = new();
        }
    }

    public static void Save()
    {
        try
        {
            Directory.CreateDirectory(ProfileStore.DataDir);
            // Written aside and moved into place: the service reads this file
            // every second for the overlay and must never see half of it.
            string tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(Current, SettingsJsonContext.Default.AppSettings));
            File.Move(tmp, FilePath, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Preferences are not critical; keep running with what is in memory.
        }
    }
}

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(AppSettings))]
internal sealed partial class SettingsJsonContext : JsonSerializerContext;
