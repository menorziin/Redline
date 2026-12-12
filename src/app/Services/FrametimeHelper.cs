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

    // Creates the task and starts it. False when the administrator prompt
    // was turned down or the task could not be created.
    public static async Task<bool> EnableAsync()
    {
        string xml = Path.Combine(Path.GetTempPath(), "redline-frametime-task.xml");
        await File.WriteAllTextAsync(xml, TaskXml(), Encoding.Unicode);
        try
        {
            int code = await RunElevatedAsync(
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
        int code = await RunElevatedAsync($"/c schtasks /Delete /F /TN \"{TaskName}\"");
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
    private static async Task<int> RunElevatedAsync(string arguments)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo("cmd.exe", arguments)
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
