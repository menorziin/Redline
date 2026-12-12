using System.Runtime.InteropServices;

namespace Redline.Services;

public readonly record struct GameFsrInfo(bool Upscaler, bool FrameGen);

// Whether a game has the FSR 3.1 DLLs the driver's FSR 4 upgrade works
// with, looked for the same way as the service's game notice
// (game_notify.cpp): next to the executable, in the folders beside it and
// one level up. Only file names are checked; nothing touches the game.
public static class GameFsr
{
    // The executable behind a window, or null for Windows itself and
    // Redline, which are never games. QueryFullProcessImageName needs only
    // the limited query right, which Task Manager uses too.
    public static string? GameExe(IntPtr window)
    {
        if (window == IntPtr.Zero)
            return null;
        GetWindowThreadProcessId(window, out uint pid);
        IntPtr process = OpenProcess(ProcessQueryLimitedInformation, false, pid);
        if (process == IntPtr.Zero)
            return null;
        try
        {
            var buf = new char[1024];
            int size = buf.Length;
            if (!QueryFullProcessImageNameW(process, 0, buf, ref size))
                return null;
            string path = new(buf, 0, size);
            string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            string name = Path.GetFileName(path);
            if (path.StartsWith(windows, StringComparison.OrdinalIgnoreCase) ||
                name.Equals("Redline.exe", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("redline-service.exe", StringComparison.OrdinalIgnoreCase))
                return null;
            return path;
        }
        finally
        {
            CloseHandle(process);
        }
    }

    public static GameFsrInfo Detect(string exePath)
    {
        bool upscaler = false, frameGen = false;
        foreach (string dir in CandidateDirs(Path.GetDirectoryName(exePath)))
        {
            // FSR 3.1.0 to 3.1.3 ship one DLL; 3.1.4 and later split the
            // upscaler and frame generation. The upgrade is DX12 only.
            bool combined = File.Exists(Path.Combine(dir, "amd_fidelityfx_dx12.dll"));
            upscaler |= combined || File.Exists(Path.Combine(dir, "amd_fidelityfx_upscaler_dx12.dll"));
            frameGen |= combined || File.Exists(Path.Combine(dir, "amd_fidelityfx_framegeneration_dx12.dll"));
            if (upscaler && frameGen)
                break;
        }
        return new GameFsrInfo(upscaler, frameGen);
    }

    private static IEnumerable<string> CandidateDirs(string? exeDir)
    {
        if (string.IsNullOrEmpty(exeDir))
            yield break;
        yield return exeDir;
        IEnumerable<string> subdirs;
        try
        {
            subdirs = Directory.EnumerateDirectories(exeDir).Take(64).ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            subdirs = [];
        }
        foreach (string sub in subdirs)
            yield return sub;
        string? parent = Path.GetDirectoryName(exeDir);
        if (!string.IsNullOrEmpty(parent) && parent != Path.GetPathRoot(exeDir))
            yield return parent;
    }

    private const uint ProcessQueryLimitedInformation = 0x1000;

    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageNameW(IntPtr process, uint flags, [Out] char[] buffer, ref int size);
    [DllImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool CloseHandle(IntPtr handle);
}
