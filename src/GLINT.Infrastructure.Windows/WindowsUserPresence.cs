using System.Runtime.InteropServices;
using GLINT.Core.Memory;

namespace GLINT.Infrastructure.Windows;

/// <summary>Idle time from the last keyboard/mouse input anywhere in the session.</summary>
public sealed partial class WindowsUserPresence : IUserPresence
{
    public TimeSpan IdleTime
    {
        get
        {
            var info = new LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf<LASTINPUTINFO>() };
            if (!GetLastInputInfo(ref info)) return TimeSpan.Zero; // unknown: assume present
            return TimeSpan.FromMilliseconds((uint)Environment.TickCount - info.dwTime); // uint math handles the 49-day wrap
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LASTINPUTINFO { public uint cbSize, dwTime; }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetLastInputInfo(ref LASTINPUTINFO info);
}
