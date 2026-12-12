using System.Text.Json.Serialization;

namespace Redline.Shared;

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
    [JsonPropertyName("vram")] public VramSection? Vram { get; set; }
    [JsonPropertyName("fan")] public FanSection? Fan { get; set; }
}

public sealed class GfxSection
{
    [JsonPropertyName("min_mhz")] public int? MinMhz { get; set; }
    [JsonPropertyName("max_mhz")] public int? MaxMhz { get; set; }
    [JsonPropertyName("voltage_mv")] public int? VoltageMv { get; set; }
}

public sealed class VramSection
{
    [JsonPropertyName("max_mhz")] public int? MaxMhz { get; set; }
    // default, fast, fast_2, automatic, level_1, level_2
    [JsonPropertyName("timing")] public string? Timing { get; set; }
}

public sealed class FanSection
{
    [JsonPropertyName("zero_rpm")] public bool? ZeroRpm { get; set; }
    [JsonPropertyName("curve")] public List<FanPointEntry>? Curve { get; set; }
    // °C the GPU has to cool before the fan slows down; run by the service.
    [JsonPropertyName("hysteresis")] public int? Hysteresis { get; set; }
}

public sealed class FanPointEntry
{
    [JsonPropertyName("temp")] public int Temp { get; set; }
    [JsonPropertyName("speed")] public int Speed { get; set; }
}

[JsonSourceGenerationOptions(WriteIndented = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(Profile))]
public sealed partial class ProfileJsonContext : JsonSerializerContext;
