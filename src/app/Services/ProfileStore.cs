using System.Text.Json;

using Redline.Shared;

namespace Redline.Services;

public static class ProfileStore
{
    public static string DataDir { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Redline");

    public static string ProfilePath { get; } = Path.Combine(DataDir, "profile.json");

    // The user's own tuning, kept aside while the quick panel has a preset
    // in profile.json, so switching back brings it again (SwitchToPreset).
    public static string CustomPath { get; } = Path.Combine(DataDir, "profile.custom.json");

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

    // Manual tuning that changes something (not only a preset).
    public static bool IsCustom(Profile? p) =>
        p is not null && p.Tuning.Preset is null &&
        (p.Tuning.PowerLimit is not null || p.Tuning.Gfx is not null || p.Tuning.Vram is not null || p.Tuning.Fan is not null);

    // The user's own tuning: profile.json when it holds it, else the copy
    // kept aside by SwitchToPreset.
    public static Profile? LoadCustom()
    {
        if (Load() is { } current && IsCustom(current))
            return current;
        try
        {
            if (!File.Exists(CustomPath))
                return null;
            using var stream = File.OpenRead(CustomPath);
            var kept = JsonSerializer.Deserialize(stream, ProfileJsonContext.Default.Profile);
            return IsCustom(kept) ? kept : null;
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    // Saves a profile with only this preset, first keeping the user's own
    // tuning aside if profile.json holds it. Applying is up to the caller.
    public static void SwitchToPreset(string preset)
    {
        Profile? current = Load();
        if (IsCustom(current))
        {
            Directory.CreateDirectory(DataDir);
            string tmp = CustomPath + ".tmp";
            File.Copy(ProfilePath, tmp, overwrite: true);
            File.Move(tmp, CustomPath, overwrite: true);
        }
        var profile = new Profile { Gpu = current?.Gpu ?? 0, ApplyOnStartup = current?.ApplyOnStartup ?? true };
        profile.Tuning.Preset = preset;
        Save(profile);
    }

    // Puts the user's own tuning back in profile.json, if there is one.
    public static bool SwitchToCustom()
    {
        if (LoadCustom() is not { } custom)
            return false;
        Save(custom);
        return true;
    }

    public static void Delete()
    {
        if (File.Exists(ProfilePath))
            File.Delete(ProfilePath);
    }
}
