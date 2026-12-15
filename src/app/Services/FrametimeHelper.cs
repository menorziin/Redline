using System.Diagnostics;
using System.IO.MemoryMappedFiles;
using System.Security;
using System.Security.Principal;
using System.Text;

namespace Redline.Services;

// The frame time helper (redline-service.exe --monitor, see the service's
// frametime.h): it reads the frame events Windows logs, which needs
// administrator rights, so it runs from a scheduled task with the highest
// privileges, started at logon. Turning it on asks for administrator once,
// to create that task; after that it starts with Windows by itself.
public static class FrametimeHelper
{
    public const string TaskName = "Redline Frametime";
    private const string MapName = @"Local\RedlineFrametime";
    private const string StopName = @"Local\RedlineFrametimeStop";
    private const uint Magic = 0x54464C52; // "RLFT", same as the service
    // Offsets in the shared memory (frametime.cpp's Shared, version 2 and later).
    private const int CpuTempTickOffset = 4128;
    private const int CpuTempOffset = 4136;
    private const int SharedSize = 4144;
    // Version 3 and later: the CPU package power.
    private const int CpuPowerOffset = 4140;
    private const int CpuPowerTickOffset = 4144;
    private const int SharedSizeV3 = 4152;

    // Whether the helper is running: it marks the shared memory every 250 ms.
    public static bool IsRunning()
    {
        try
        {
            using var map = MemoryMappedFile.OpenExisting(MapName, MemoryMappedFileRights.Read);
            using var view = map.CreateViewAccessor(0, 16, MemoryMappedFileAccess.Read);
            if (view.ReadUInt32(0) != Magic)
                return false;
            ulong heartbeat = view.ReadUInt64(8);
            return (ulong)Environment.TickCount64 - heartbeat < 3000;
        }
        catch (Exception e) when (e is FileNotFoundException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    // The CPU temperature the helper reads through PawnIO, in °C, if any.
    public static double? CpuTemperature()
    {
        try
        {
            using var map = MemoryMappedFile.OpenExisting(MapName, MemoryMappedFileRights.Read);
            using var view = map.CreateViewAccessor(0, SharedSize, MemoryMappedFileAccess.Read);
            if (view.ReadUInt32(0) != Magic || view.ReadUInt32(4) < 2)
                return null;
            ulong now = (ulong)Environment.TickCount64;
            if (now - view.ReadUInt64(8) > 3000 || now - view.ReadUInt64(CpuTempTickOffset) > 3000)
                return null;
            int hundredths = view.ReadInt32(CpuTempOffset);
            return hundredths > 0 ? hundredths / 100.0 : null;
        }
        catch (Exception e) when (e is FileNotFoundException or IOException or UnauthorizedAccessException
                                      or ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    // The frame rate of the game in front over about the last second, from
    // the frame times the helper measures (frametime.cpp: lastFrame at 16,
    // the count at 28, a ring of 1024 frame times in ms from 32). The
    // helper keeps measuring the game while the quick panel has focus.
    public static double? Fps()
    {
        const int lastFrameOffset = 16, countOffset = 28, ringOffset = 32, ring = 1024;
        try
        {
            using var map = MemoryMappedFile.OpenExisting(MapName, MemoryMappedFileRights.Read);
            using var view = map.CreateViewAccessor(0, SharedSize, MemoryMappedFileAccess.Read);
            if (view.ReadUInt32(0) != Magic || view.ReadUInt32(4) < 2)
                return null;
            ulong now = (ulong)Environment.TickCount64;
            if (now - view.ReadUInt64(8) > 3000 || now - view.ReadUInt64(lastFrameOffset) > 1500)
                return null;
            int count = view.ReadInt32(countOffset);
            double sum = 0;
            int frames = 0;
            for (int i = count - 1; i >= 0 && frames < ring && sum < 1000; --i, ++frames)
                sum += view.ReadSingle(ringOffset + (i % ring) * sizeof(float));
            return frames > 0 && sum > 0 ? frames * 1000.0 / sum : null;
        }
        catch (Exception e) when (e is FileNotFoundException or IOException or UnauthorizedAccessException
                                      or ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    // The 1% low and the average frame time of the game in front, worked out
    // like the overlay does (frametime.cpp's frameStatsRead): the average over
    // the latest second of frames, the 1% low from the slowest 1% of all the
    // frames kept.
    public readonly record struct FrameStats(double Low1Fps, double AverageMs);

    public static FrameStats? ReadFrameStats()
    {
        if (RecentFrameTimes(1023, out _) is not { } frames)
            return null;
        double sum = 0;
        int used = 0;
        for (int i = frames.Length - 1; i >= 0 && sum < 1000; --i, ++used)
            sum += frames[i];
        double average = used > 0 ? sum / used : 0;
        Array.Sort(frames);
        double p99 = frames[(int)Math.Floor(0.99 * (frames.Length - 1))];
        double low = p99 > 0 ? 1000.0 / p99 : 0;
        return average > 0 ? new FrameStats(low, average) : null;
    }

    // The latest frame times of the game in front, in ms, oldest first (at
    // most max, and never more than the ring holds minus the one being
    // written), with the process they belong to. Null when the helper isn't
    // running or nothing has drawn a frame lately, like Fps().
    public static double[]? RecentFrameTimes(int max, out int pid)
    {
        const int lastFrameOffset = 16, pidOffset = 24, countOffset = 28, ringOffset = 32, ring = 1024;
        pid = 0;
        try
        {
            using var map = MemoryMappedFile.OpenExisting(MapName, MemoryMappedFileRights.Read);
            using var view = map.CreateViewAccessor(0, SharedSize, MemoryMappedFileAccess.Read);
            if (view.ReadUInt32(0) != Magic || view.ReadUInt32(4) < 2)
                return null;
            ulong now = (ulong)Environment.TickCount64;
            if (now - view.ReadUInt64(8) > 3000 || now - view.ReadUInt64(lastFrameOffset) > 1500)
                return null;
            int count = view.ReadInt32(countOffset);
            int n = Math.Min(Math.Min(count, ring - 1), Math.Max(max, 0));
            if (n < 2)
                return null;
            var frames = new double[n];
            for (int i = 0; i < n; i++)
                frames[i] = view.ReadSingle(ringOffset + ((count - n + i) % ring) * sizeof(float));
            pid = view.ReadInt32(pidOffset);
            return frames;
        }
        catch (Exception e) when (e is FileNotFoundException or IOException or UnauthorizedAccessException
                                      or ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    // The CPU package power the helper reads through PawnIO, in W, if any.
    public static double? CpuPower()
    {
        try
        {
            using var map = MemoryMappedFile.OpenExisting(MapName, MemoryMappedFileRights.Read);
            using var view = map.CreateViewAccessor(0, SharedSizeV3, MemoryMappedFileAccess.Read);
            if (view.ReadUInt32(0) != Magic || view.ReadUInt32(4) < 3)
                return null;
            ulong now = (ulong)Environment.TickCount64;
            if (now - view.ReadUInt64(8) > 3000 || now - view.ReadUInt64(CpuPowerTickOffset) > 3000)
                return null;
            int tenths = view.ReadInt32(CpuPowerOffset);
            return tenths > 0 ? tenths / 10.0 : null;
        }
        catch (Exception e) when (e is FileNotFoundException or IOException or UnauthorizedAccessException
                                      or ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    // --- PawnIO, for the CPU temperature (the service's cputemp.h) ------

    private static string PawnIoSetup => Path.Combine(AppContext.BaseDirectory, "pawnio", "PawnIO_setup.exe");

    public static bool IsPawnIoInstalled()
    {
        using var key = Microsoft.Win32.RegistryKey.OpenBaseKey(Microsoft.Win32.RegistryHive.LocalMachine,
            Microsoft.Win32.RegistryView.Registry64);
        using var entry = key.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\PawnIO");
        if (entry?.GetValue("InstallLocation") is string dir && File.Exists(Path.Combine(dir, "PawnIOLib.dll")))
            return true;
        string fallback = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "PawnIO", "PawnIOLib.dll");
        return File.Exists(fallback);
    }

    public static bool CanInstallPawnIo => File.Exists(PawnIoSetup);

    // Runs the PawnIO setup that ships with Redline, silently.
    public static async Task<bool> InstallPawnIoAsync()
    {
        int code = await RunElevatedAsync(PawnIoSetup, "-install -silent");
        Log.Info($"cpu temperature: PawnIO setup exited with {code}");
        return code == 0 || code == 3010; // 3010: done, restart suggested
    }

    // Creates the task and starts it. False when the administrator prompt
    // was turned down or the task could not be created.
    public static async Task<bool> EnableAsync()
    {
        string xml = Path.Combine(Path.GetTempPath(), "redline-frametime-task.xml");
        await File.WriteAllTextAsync(xml, TaskXml(), Encoding.Unicode);
        try
        {
            int code = await RunElevatedAsync("cmd.exe",
                $"/c schtasks /Create /F /TN \"{TaskName}\" /XML \"{xml}\" && schtasks /Run /TN \"{TaskName}\"");
            if (code != 0)
                Log.Warn($"frametime: creating the task failed ({code})");
            else
                Log.Info("frametime: helper turned on");
            return code == 0;
        }
        finally
        {
            try { File.Delete(xml); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    // Removes the task and stops the helper.
    public static async Task<bool> DisableAsync()
    {
        int code = await RunElevatedAsync("cmd.exe", $"/c schtasks /Delete /F /TN \"{TaskName}\"");
        // The helper listens for this; it runs elevated, so it can't be ended
        // from here.
        if (EventWaitHandle.TryOpenExisting(StopName, out var stop))
        {
            using (stop)
                stop.Set();
        }
        Log.Info($"frametime: helper turned off ({code})");
        // Anything but a cancelled prompt counts: a task already gone is off too.
        return code != -1;
    }

    // -1 when the administrator prompt was cancelled.
    private static async Task<int> RunElevatedAsync(string file, string arguments)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo(file, arguments)
            {
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden,
            });
            if (process is null)
                return -1;
            await process.WaitForExitAsync();
            return process.ExitCode;
        }
        catch (System.ComponentModel.Win32Exception e)
        {
            Log.Warn($"frametime: {e.Message}");
            return -1;
        }
    }

    // Starts at logon of this user, with the highest privileges the user has,
    // and keeps running; one at a time.
    private static string TaskXml()
    {
        string sid = WindowsIdentity.GetCurrent().User?.Value ?? "";
        string command = SecurityElement.Escape(Autostart.ServicePath) ?? "";
        return $"""
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <RegistrationInfo>
                <Description>Redline: measures frame times for the overlay.</Description>
              </RegistrationInfo>
              <Triggers>
                <LogonTrigger>
                  <Enabled>true</Enabled>
                  <UserId>{sid}</UserId>
                </LogonTrigger>
              </Triggers>
              <Principals>
                <Principal id="Author">
                  <UserId>{sid}</UserId>
                  <LogonType>InteractiveToken</LogonType>
                  <RunLevel>HighestAvailable</RunLevel>
                </Principal>
              </Principals>
              <Settings>
                <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
                <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
                <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
                <AllowHardTerminate>true</AllowHardTerminate>
                <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
                <Priority>7</Priority>
              </Settings>
              <Actions Context="Author">
                <Exec>
                  <Command>{command}</Command>
                  <Arguments>--monitor</Arguments>
                </Exec>
              </Actions>
            </Task>
            """;
    }
}
