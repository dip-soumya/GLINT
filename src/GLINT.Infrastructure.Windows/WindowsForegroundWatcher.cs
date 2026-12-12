using System.Diagnostics;
using System.Runtime.InteropServices;
using GLINT.Core.Focus;

namespace GLINT.Infrastructure.Windows;

/// <summary>Foreground window title, its process name, and whether something fullscreen (game, video, slideshow) is in front.</summary>
public sealed partial class WindowsForegroundWatcher : IForegroundWatcher
{
    private (int Pid, string Name) _lastProcess;

    public unsafe ForegroundInfo? Current()
    {
        var hwnd = GetForegroundWindow();
        if (hwnd == 0) return null;
        GetWindowThreadProcessId(hwnd, out var pid);
        var buffer = stackalloc char[512];
        var length = GetWindowTextW(hwnd, buffer, 512);
        var title = new string(buffer, 0, Math.Max(0, length));
        return new ForegroundInfo(ProcessName(pid), title, IsFullscreen());
    }

    private string ProcessName(int pid)
    {
        if (_lastProcess.Pid == pid) return _lastProcess.Name;
        string name;
        try
        {
            using var p = Process.GetProcessById(pid);
            name = p.ProcessName;
        }
        catch (ArgumentException) { name = ""; } // exited in the meantime
        catch (InvalidOperationException) { name = ""; }
        _lastProcess = (pid, name);
        return name;
    }

    /// <summary>The shell's own notion of "don't disturb": fullscreen app, exclusive D3D game, or presentation mode.</summary>
    private static bool IsFullscreen()
        => SHQueryUserNotificationState(out var state) == 0 && state is QUNS_BUSY or QUNS_RUNNING_D3D_FULL_SCREEN or QUNS_PRESENTATION_MODE;

    private const int QUNS_BUSY = 2, QUNS_RUNNING_D3D_FULL_SCREEN = 3, QUNS_PRESENTATION_MODE = 4;

    [LibraryImport("user32.dll")] private static partial nint GetForegroundWindow();
    [LibraryImport("user32.dll")] private static partial uint GetWindowThreadProcessId(nint hwnd, out int processId);
    [LibraryImport("user32.dll")] private static unsafe partial int GetWindowTextW(nint hwnd, char* text, int max);
    [LibraryImport("shell32.dll")] private static partial int SHQueryUserNotificationState(out int state);
}
