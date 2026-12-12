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

    private const int GWL_STYLE = -16;
    private const long WS_POPUP = 0x80000000, WS_DLGFRAME = 0x00400000, WS_SYSMENU = 0x00080000;
    private const uint SWP_NOSIZE = 0x1, SWP_NOMOVE = 0x2, SWP_NOZORDER = 0x4, SWP_NOACTIVATE = 0x10, SWP_FRAMECHANGED = 0x20;

    [LibraryImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static partial nint GetWindowLongPtr(nint hwnd, int index);

    [LibraryImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static partial nint SetWindowLongPtr(nint hwnd, int index, nint value);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWindowPos(nint hwnd, nint insertAfter, int x, int y, int cx, int cy, uint flags);

    /// <summary>
    /// A borderless AppWindow keeps WS_DLGFRAME, whose 1 px frame shows through a window region.
    /// A plain popup has no non-client frame at all.
    /// </summary>
    internal static void MakeFramelessPopup(nint hwnd)
    {
        var style = (long)GetWindowLongPtr(hwnd, GWL_STYLE);
        SetWindowLongPtr(hwnd, GWL_STYLE, (nint)((style & ~(WS_DLGFRAME | WS_SYSMENU)) | WS_POPUP));
        SetWindowPos(hwnd, 0, 0, 0, 0, 0, SWP_NOSIZE | SWP_NOMOVE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
    }

    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33, DWMWA_BORDER_COLOR = 34;
    private const int DWMWCP_DONOTROUND = 1, DWMWA_COLOR_NONE = unchecked((int)0xFFFFFFFE);

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmSetWindowAttribute(nint hwnd, int attribute, ref int value, int size);

    /// <summary>Win11 DWM draws a rounded border outside any window region. Pre-Win11 ignores both attributes.</summary>
    internal static void RemoveDwmBorder(nint hwnd)
    {
        int corner = DWMWCP_DONOTROUND, color = DWMWA_COLOR_NONE;
        _ = DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref corner, sizeof(int));
        _ = DwmSetWindowAttribute(hwnd, DWMWA_BORDER_COLOR, ref color, sizeof(int));
    }

    private const uint WM_GETMINMAXINFO = 0x0024;

    [StructLayout(LayoutKind.Sequential)]
    private struct MINMAXINFO { public POINT Reserved, MaxSize, MaxPosition, MinTrackSize, MaxTrackSize; }

    [LibraryImport("comctl32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool SetWindowSubclass(nint hwnd, delegate* unmanaged<nint, uint, nint, nint, nuint, nuint, nint> proc, nuint id, nuint refData);

    [LibraryImport("comctl32.dll")]
    private static partial nint DefSubclassProc(nint hwnd, uint msg, nint wParam, nint lParam);

    /// <summary>Drops the system minimum track size (~130 px wide) so a borderless window can be smaller than a captioned one.</summary>
    internal static unsafe void RemoveMinimumSize(nint hwnd) => SetWindowSubclass(hwnd, &NoMinSizeProc, 1, 0);

    [UnmanagedCallersOnly]
    private static unsafe nint NoMinSizeProc(nint hwnd, uint msg, nint wParam, nint lParam, nuint id, nuint refData)
    {
        var result = DefSubclassProc(hwnd, msg, wParam, lParam);
        if (msg == WM_GETMINMAXINFO) ((MINMAXINFO*)lParam)->MinTrackSize = new POINT { X = 1, Y = 1 };
        return result;
    }

    internal const uint WM_HOTKEY = 0x0312;
    internal const uint MOD_NOREPEAT = 0x4000; // other MOD_* values match GLINT.Core.Settings.HotkeyModifiers

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool RegisterHotKey(nint hwnd, int id, uint modifiers, uint virtualKey);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool UnregisterHotKey(nint hwnd, int id);

    [LibraryImport("user32.dll")]
    private static partial short GetAsyncKeyState(int virtualKey);

    internal static bool IsKeyDown(uint virtualKey) => (GetAsyncKeyState((int)virtualKey) & 0x8000) != 0;

    /// <summary>Return true when the message was handled (the window's own procedure is then skipped).</summary>
    internal delegate bool MessageHook(uint msg, nint wParam, nint lParam);

    /// <summary>Routes a window's messages through <paramref name="hook"/>. Free the returned handle after removing the hook.</summary>
    internal static unsafe GCHandle HookMessages(nint hwnd, nuint id, MessageHook hook)
    {
        var handle = GCHandle.Alloc(hook);
        SetWindowSubclass(hwnd, &HookProc, id, (nuint)GCHandle.ToIntPtr(handle));
        return handle;
    }

    [LibraryImport("comctl32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool RemoveWindowSubclass(nint hwnd, delegate* unmanaged<nint, uint, nint, nint, nuint, nuint, nint> proc, nuint id);

    internal static unsafe void UnhookMessages(nint hwnd, nuint id) => RemoveWindowSubclass(hwnd, &HookProc, id);

    [UnmanagedCallersOnly]
    private static nint HookProc(nint hwnd, uint msg, nint wParam, nint lParam, nuint id, nuint refData)
    {
        try
        {
            // An exception escaping into the native window procedure would kill the process.
            if (GCHandle.FromIntPtr((nint)refData).Target is MessageHook hook && hook(msg, wParam, lParam)) return 0;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { }
        return DefSubclassProc(hwnd, msg, wParam, lParam);
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWindowDisplayAffinity(nint hwnd, uint affinity);

    /// <summary>Keeps a window out of screenshots (GLINT's own and other apps'), so the model never sees or aims at it.</summary>
    internal static void ExcludeFromCapture(nint hwnd) => SetWindowDisplayAffinity(hwnd, 0x11 /* WDA_EXCLUDEFROMCAPTURE */);

    internal static double ScaleFor(nint hwnd) => GetDpiForWindow(hwnd) is var dpi and > 0 ? dpi / 96.0 : 1.0;
}
