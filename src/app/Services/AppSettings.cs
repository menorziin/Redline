using System.Text.Json;
using System.Text.Json.Serialization;

namespace Redline.Services;

// App preferences (settings.json next to profile.json). Read once at
// startup; the service reads the language and game notices from here too.
public sealed class AppSettings
{
    // "system", "light" or "dark".
    [JsonPropertyName("theme")] public string Theme { get; set; } = "system";

    // "system" or a language tag from Loc.Languages.
    [JsonPropertyName("language")] public string Language { get; set; } = "system";

    // Read by the service: show the FSR 4 notice when a game starts.
    [JsonPropertyName("game_notifications")] public bool GameNotifications { get; set; } = true;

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
            File.WriteAllText(FilePath, JsonSerializer.Serialize(Current, SettingsJsonContext.Default.AppSettings));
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
