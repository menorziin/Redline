using System.Diagnostics;
using Microsoft.Win32;

namespace Redline.Services;

// The service owns autostart; the app only flips the same Run key.
public static class Autostart
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "Redline";

    public static string ServicePath { get; } = Path.Combine(AppContext.BaseDirectory, "redline-service.exe");

    public static bool IsEnabled
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(ValueName) is string;
        }
    }

    public static void Set(bool enable)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        if (enable)
            key.SetValue(ValueName, $"\"{ServicePath}\" --startup");
        else
            key.DeleteValue(ValueName, throwOnMissingValue: false);
    }

    public static bool IsServiceRunning() =>
        Process.GetProcessesByName("redline-service").Length > 0;

    public static void StartService()
    {
        if (IsServiceRunning() || !File.Exists(ServicePath))
            return;
        Process.Start(new ProcessStartInfo(ServicePath, "--startup") { UseShellExecute = false });
    }
}
