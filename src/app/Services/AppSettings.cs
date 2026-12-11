using System.Text.Json;
using System.Text.Json.Serialization;

namespace Redline.Services;

// App preferences (settings.json next to profile.json). Read once at
// startup; the service reads the language, game notices and overlay from here too.
public sealed class AppSettings
{
    // "system", "light" or "dark".
    [JsonPropertyName("theme")] public string Theme { get; set; } = "system";

    // "system" or a language tag from Loc.Languages.
    [JsonPropertyName("language")] public string Language { get; set; } = "system";

    // Read by the service: show the FSR 4 notice when a game starts.
    [JsonPropertyName("game_notifications")] public bool GameNotifications { get; set; } = true;

    // Read by the service, which draws the overlay. Metrics are names joined
    // by commas, in the service's terms (overlay.cpp).
    [JsonPropertyName("overlay_enabled")] public bool OverlayEnabled { get; set; }
    [JsonPropertyName("overlay_position")] public string OverlayPosition { get; set; } = "top_left";
    [JsonPropertyName("overlay_metrics")] public string OverlayMetrics { get; set; } = "fps,gpu_usage,gpu_temp,vram,cpu_usage,ram";

    // Win32 hotkey: MOD_* flags (Alt 1, Ctrl 2, Shift 4, Win 8) and a
    // virtual-key code. Ctrl+Shift+O by default.
    public const int DefaultHotkeyMods = 2 | 4;
    public const int DefaultHotkeyKey = 0x4F;
    [JsonPropertyName("overlay_hotkey_mods")] public int OverlayHotkeyMods { get; set; } = DefaultHotkeyMods;
    [JsonPropertyName("overlay_hotkey_key")] public int OverlayHotkeyKey { get; set; } = DefaultHotkeyKey;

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
