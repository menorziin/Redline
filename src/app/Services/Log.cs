using static Redline.Native.RedlineNative;

namespace Redline.Services;

// App log (%APPDATA%\Redline\logs\app.log), written through the core so
// driver calls and app events end up in one timeline.
public static class Log
{
    public static string Dir { get; } = Path.Combine(ProfileStore.DataDir, "logs");

    private static bool _open;

    public static void Open()
    {
        try
        {
            _open = rl_log_open(Path.Combine(Dir, "app.log"), "app") == RL_OK;
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
        {
            _open = false;
        }
    }

    public static void Info(string message) => Write(0, message);
    public static void Warn(string message) => Write(1, message);
    public static void Error(string message) => Write(2, message);

    private static void Write(int level, string message)
    {
        if (!_open)
            return;
        try
        {
            rl_log_write(level, message);
        }
        catch (Exception)
        {
            // Logging must never take the app down.
        }
    }
}
