using System.Text.Json;
using System.Text.Json.Serialization;

namespace Redline.Services;

// When the running stress test started and how long it lasts. The driver
// keeps running it if the app is closed, but only the process that
// started it gets the result, so a reopened app uses this file to show
// that a test is still in progress.
public sealed class StressSession
{
    [JsonPropertyName("started")] public DateTime StartedUtc { get; set; }
    [JsonPropertyName("seconds")] public int Seconds { get; set; }

    [JsonIgnore] public DateTime EndsUtc => StartedUtc.AddSeconds(Seconds);
    [JsonIgnore] public bool IsActive => DateTime.UtcNow < EndsUtc;

    private static string FilePath => Path.Combine(ProfileStore.DataDir, "stress.json");

    public static StressSession? Load()
    {
        try
        {
            if (!File.Exists(FilePath))
                return null;
            return JsonSerializer.Deserialize(File.ReadAllText(FilePath), StressJsonContext.Default.StressSession);
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public static StressSession Start(int seconds)
    {
        var session = new StressSession { StartedUtc = DateTime.UtcNow, Seconds = seconds };
        try
        {
            Directory.CreateDirectory(ProfileStore.DataDir);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(session, StressJsonContext.Default.StressSession));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Only affects showing progress after a restart.
        }
        return session;
    }

    public static void Clear()
    {
        try
        {
            File.Delete(FilePath);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }
}

[JsonSerializable(typeof(StressSession))]
internal sealed partial class StressJsonContext : JsonSerializerContext;
