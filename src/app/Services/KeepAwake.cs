using System.Runtime.InteropServices;

namespace Redline.Services;

// Keeps the screen on and the PC awake while a stress test runs. With no
// mouse or keyboard input for five minutes Windows turns the monitor off,
// which looks exactly like the driver crashing.
internal static partial class KeepAwake
{
    private const uint EsContinuous = 0x80000000;
    private const uint EsSystemRequired = 0x00000001;
    private const uint EsDisplayRequired = 0x00000002;

    private static bool s_on;

    [LibraryImport("kernel32.dll")]
    private static partial uint SetThreadExecutionState(uint flags);

    // Call from the UI thread: the request belongs to the calling thread.
    public static void Set(bool on)
    {
        if (on == s_on)
            return;
        s_on = on;
        SetThreadExecutionState(on ? EsContinuous | EsSystemRequired | EsDisplayRequired : EsContinuous);
    }
}
