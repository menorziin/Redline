using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Redline.Services;

public enum StressOutcome { Running, Passed, Failed, Stopped, Error }

// A stress test run by a helper process (redline-service.exe --stress N).
// AMD's test cannot be stopped once started, but it stops with the process
// that started it, so running it in a helper is what makes Stop possible:
// Stop ends the helper. stress.json records which helper is running, so a
// reopened app still shows the test; the helper leaves the outcome in
// stress.result.
public sealed class StressSession
{
    [JsonPropertyName("started")] public DateTime StartedUtc { get; set; }
    [JsonPropertyName("seconds")] public int Seconds { get; set; }
    [JsonPropertyName("pid")] public int Pid { get; set; }
    [JsonPropertyName("stopped")] public bool Stopped { get; set; }

    [JsonIgnore] public DateTime EndsUtc => StartedUtc.AddSeconds(Seconds);

    private static string FilePath => Path.Combine(ProfileStore.DataDir, "stress.json");
    private static string ResultPath => Path.Combine(ProfileStore.DataDir, "stress.result");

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

    // Throws when the helper cannot be started.
    public static StressSession Start(int seconds)
    {
        Directory.CreateDirectory(ProfileStore.DataDir);
        TryDelete(ResultPath);
        var process = Process.Start(new ProcessStartInfo(Autostart.ServicePath, $"--stress {seconds}")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
        }) ?? throw new InvalidOperationException("The stress test helper did not start.");
        var session = new StressSession { StartedUtc = DateTime.UtcNow, Seconds = seconds, Pid = process.Id };
        session.Save();
        Log.Info($"stress test helper started, pid {process.Id}, {seconds} s");
        return session;
    }

    public StressOutcome Outcome()
    {
        if (Stopped)
            return StressOutcome.Stopped;
        if (Helper() is not null)
            return StressOutcome.Running;
        // The helper is gone: it wrote how the test went, unless it was
        // ended from outside (Task Manager) or crashed.
        try
        {
            string[] parts = File.ReadAllText(ResultPath).Trim().Split(' ');
            if (parts.Length == 2 && int.TryParse(parts[0], out int pid) && pid == Pid)
                return parts[1] switch
                {
                    "passed" => StressOutcome.Passed,
                    "failed" => StressOutcome.Failed,
                    _ => StressOutcome.Error,
                };
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
        return StressOutcome.Stopped;
    }

    public void Stop()
    {
        // Only a test that is still running counts as stopped; one that has
        // just finished keeps its real result.
        var helper = Helper();
        if (helper is null)
            return;
        try
        {
            helper.Kill();
            Stopped = true;
            Save();
            Log.Info($"stress test stopped by the user, pid {Pid}");
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // It finished in the meantime.
        }
    }

    public static void Clear()
    {
        TryDelete(FilePath);
        TryDelete(ResultPath);
    }

    // The helper, if still running. Checks the name and start time too:
    // Windows reuses process ids.
    private Process? Helper()
    {
        try
        {
            var p = Process.GetProcessById(Pid);
            if (p.HasExited || !p.ProcessName.Equals("redline-service", StringComparison.OrdinalIgnoreCase))
                return null;
            return Math.Abs((p.StartTime.ToUniversalTime() - StartedUtc).TotalSeconds) < 30 ? p : null;
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    private void Save()
    {
        try
        {
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, StressJsonContext.Default.StressSession));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Only affects showing progress after the app is reopened.
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }
}

[JsonSerializable(typeof(StressSession))]
internal sealed partial class StressJsonContext : JsonSerializerContext;
