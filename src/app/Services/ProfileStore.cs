using System.Text.Json;
using System.Text.Json.Serialization;

namespace Redline.Services;

// profile.json, shared with redline-service (see docs/PROFILE.md).
public sealed class Profile
{
    [JsonPropertyName("version")] public int Version { get; set; } = 1;
    [JsonPropertyName("gpu")] public int Gpu { get; set; }
    [JsonPropertyName("apply_on_startup")] public bool ApplyOnStartup { get; set; } = true;
    [JsonPropertyName("tuning")] public TuningSection Tuning { get; set; } = new();
}

public sealed class TuningSection
{
    // power_saver, quiet, balanced, turbo, rage. Null means manual tuning.
    [JsonPropertyName("preset")] public string? Preset { get; set; }
    [JsonPropertyName("power_limit")] public int? PowerLimit { get; set; }
    [JsonPropertyName("gfx")] public GfxSection? Gfx { get; set; }
    [JsonPropertyName("fan")] public FanSection? Fan { get; set; }
}

public sealed class GfxSection
{
    [JsonPropertyName("min_mhz")] public int? MinMhz { get; set; }
    [JsonPropertyName("max_mhz")] public int? MaxMhz { get; set; }
    [JsonPropertyName("voltage_mv")] public int? VoltageMv { get; set; }
}

public sealed class FanSection
{
    [JsonPropertyName("zero_rpm")] public bool? ZeroRpm { get; set; }
    [JsonPropertyName("curve")] public List<FanPointEntry>? Curve { get; set; }
}

public sealed class FanPointEntry
{
    [JsonPropertyName("temp")] public int Temp { get; set; }
    [JsonPropertyName("speed")] public int Speed { get; set; }
}

[JsonSourceGenerationOptions(WriteIndented = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(Profile))]
internal sealed partial class ProfileJsonContext : JsonSerializerContext;

public static class ProfileStore
{
    public static string DataDir { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Redline");

    public static string ProfilePath { get; } = Path.Combine(DataDir, "profile.json");

    public static Profile? Load()
    {
        try
        {
            if (!File.Exists(ProfilePath))
                return null;
            using var stream = File.OpenRead(ProfilePath);
            return JsonSerializer.Deserialize(stream, ProfileJsonContext.Default.Profile);
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public static void Save(Profile profile)
    {
        Directory.CreateDirectory(DataDir);
        // Write to a temp file first so the service never reads a half-written profile.
        string tmp = ProfilePath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(profile, ProfileJsonContext.Default.Profile));
        File.Move(tmp, ProfilePath, overwrite: true);
    }

    public static void Delete()
    {
        if (File.Exists(ProfilePath))
            File.Delete(ProfilePath);
    }
}
