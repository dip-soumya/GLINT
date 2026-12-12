using GLINT.Core.Settings;
using Microsoft.Win32;

namespace GLINT.Infrastructure.Windows;

/// <summary>Per-user sign-in launch via HKCU\...\Run (no admin rights, shows up in Task Manager's Startup apps).</summary>
public sealed class RegistryAutoStart(string executablePath) : IAutoStart
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "GLINT";

    private string Command => $"\"{executablePath}\" {IAutoStart.BackgroundArgument}";

    /// <summary>True only when the entry points at this executable (a stale path from an old build doesn't count).</summary>
    public bool IsEnabled
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(ValueName) is string value && string.Equals(value, Command, StringComparison.OrdinalIgnoreCase);
        }
    }

    public void SetEnabled(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey, writable: true);
        if (enabled) key.SetValue(ValueName, Command, RegistryValueKind.String);
        else key.DeleteValue(ValueName, throwOnMissingValue: false);
    }
}
