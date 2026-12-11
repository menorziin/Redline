using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;

namespace Redline.Services;

// Keeps the screen on and the PC awake while a stress test runs. With no
// mouse or keyboard input for five minutes Windows turns the monitor off,
// which looks exactly like the driver crashing.
//
// The hold has an end time and lets go by itself, so it does not linger if
// the user leaves the Tuning page before the test finishes.
internal static partial class KeepAwake
{
    private const uint EsContinuous = 0x80000000;
    private const uint EsSystemRequired = 0x00000001;
    private const uint EsDisplayRequired = 0x00000002;

    private static bool s_on;
    private static DateTime s_untilUtc;
    private static DispatcherQueueTimer? s_timer;

    [LibraryImport("kernel32.dll")]
    private static partial uint SetThreadExecutionState(uint flags);

    // Call from the UI thread: the request belongs to the calling thread,
    // and the timer that releases it runs there too.
    public static void Until(DateTime untilUtc, DispatcherQueue queue)
    {
        s_untilUtc = untilUtc;
        if (!s_on)
        {
            s_on = true;
            SetThreadExecutionState(EsContinuous | EsSystemRequired | EsDisplayRequired);
        }
        if (s_timer is null)
        {
            s_timer = queue.CreateTimer();
            s_timer.Interval = TimeSpan.FromSeconds(5);
            s_timer.Tick += (_, _) =>
            {
                if (DateTime.UtcNow >= s_untilUtc)
                    Release();
            };
        }
        s_timer.Start();
    }

    public static void Release()
    {
        s_timer?.Stop();
        if (!s_on)
            return;
        s_on = false;
        SetThreadExecutionState(EsContinuous);
    }
}
