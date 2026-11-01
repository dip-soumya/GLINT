using System.Runtime.InteropServices;

namespace GLINT.App.Shell;

/// <summary>Minimal Win32 surface. Every call here is documented, user-mode and needs no elevation.</summary>
internal static partial class NativeMethods
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct POINT { public int X; public int Y; }

    [LibraryImport("user32.dll")]
    internal static partial uint GetDpiForWindow(nint hwnd);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool GetCursorPos(out POINT point);

    [LibraryImport("gdi32.dll")]
    internal static partial nint CreateEllipticRgn(int left, int top, int right, int bottom);

    /// <summary>On success the system owns the region handle; we must not delete it.</summary>
    [LibraryImport("user32.dll")]
    internal static partial int SetWindowRgn(nint hwnd, nint region, [MarshalAs(UnmanagedType.Bool)] bool redraw);

    [LibraryImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool DeleteObject(nint handle);

    internal static double ScaleFor(nint hwnd) => GetDpiForWindow(hwnd) is var dpi and > 0 ? dpi / 96.0 : 1.0;
}
