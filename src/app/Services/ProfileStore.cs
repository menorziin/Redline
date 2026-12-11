using System.Text.Json;

using Redline.Shared;

namespace Redline.Services;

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
