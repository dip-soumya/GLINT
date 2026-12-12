using System.Drawing;
using System.Runtime.InteropServices;
using GLINT.Core.Voice;
using GLINT.Infrastructure.Windows.Screen;
using Microsoft.UI.Dispatching;

namespace GLINT.App.Shell;

/// <summary>
/// A click-through, always-on-top, per-pixel-transparent window over the whole desktop that shows where GLINT is
/// pointing. Plain Win32 (WinUI windows can't be transparent and click-through). It is excluded from screen capture,
/// so GLINT's own screenshots never contain its markers. Use from the UI thread.
/// </summary>
internal sealed unsafe partial class PointerOverlay
{
    private static readonly TimeSpan BaseShowTime = TimeSpan.FromSeconds(8), PerExtraPoint = TimeSpan.FromSeconds(3);
    private readonly nint _hwnd;
    private readonly double _scale;
    private readonly DispatcherQueueTimer _hide;

    public PointerOverlay(DispatcherQueue dispatcher, double scale)
    {
        _scale = scale;
        _hide = dispatcher.CreateTimer();
        _hide.IsRepeating = false;
        _hide.Tick += (_, _) => Clear();

        var instance = GetModuleHandleW(null);
        fixed (char* name = ClassName)
        {
            var wc = new WNDCLASSEXW { cbSize = (uint)sizeof(WNDCLASSEXW), lpfnWndProc = &WndProc, hInstance = instance, lpszClassName = name };
            RegisterClassExW(&wc); // fails harmlessly if already registered
            _hwnd = CreateWindowExW(WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_TOPMOST | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE,
                name, name, WS_POPUP, 0, 0, 1, 1, 0, 0, instance, 0);
        }
        if (_hwnd != 0) SetWindowDisplayAffinity(_hwnd, WDA_EXCLUDEFROMCAPTURE);
    }

    public void Show(IReadOnlyList<ScreenPoint> points)
    {
        if (_hwnd == 0 || points.Count == 0) return;
        int vx = GetSystemMetrics(SM_XVIRTUALSCREEN), vy = GetSystemMetrics(SM_YVIRTUALSCREEN);
        int vw = GetSystemMetrics(SM_CXVIRTUALSCREEN), vh = GetSystemMetrics(SM_CYVIRTUALSCREEN);

        using var bitmap = PointerRenderer.Render(points, new Point(vx, vy), new Size(vw, vh), _scale);
        var screenDc = GetDC(0);
        var memDc = CreateCompatibleDC(screenDc);
        var hBitmap = bitmap.GetHbitmap(Color.FromArgb(0)); // keeps the alpha channel
        var old = SelectObject(memDc, hBitmap);
        try
        {
            var position = new POINT { X = vx, Y = vy };
            var size = new SIZE { cx = vw, cy = vh };
            var source = new POINT();
            var blend = new BLENDFUNCTION { BlendOp = 0, SourceConstantAlpha = 255, AlphaFormat = AC_SRC_ALPHA };
            UpdateLayeredWindow(_hwnd, screenDc, &position, &size, memDc, &source, 0, &blend, ULW_ALPHA);
        }
        finally
        {
            SelectObject(memDc, old);
            DeleteObject(hBitmap);
            DeleteDC(memDc);
            _ = ReleaseDC(0, screenDc);
        }
        ShowWindow(_hwnd, SW_SHOWNOACTIVATE);
        _hide.Stop();
        _hide.Interval = BaseShowTime + PerExtraPoint * (points.Count - 1);
        _hide.Start();
    }

    public void Clear()
    {
        _hide.Stop();
        if (_hwnd != 0) ShowWindow(_hwnd, SW_HIDE);
    }

    public bool IsShowing => _hwnd != 0 && IsWindowVisible(_hwnd);

    public void Destroy()
    {
        Clear();
        if (_hwnd != 0) DestroyWindow(_hwnd);
    }

    [UnmanagedCallersOnly]
    private static nint WndProc(nint hwnd, uint msg, nint wParam, nint lParam) => DefWindowProcW(hwnd, msg, wParam, lParam);

    private const string ClassName = "GLINT.PointerOverlay";
    private const uint WS_POPUP = 0x80000000;
    private const uint WS_EX_LAYERED = 0x80000, WS_EX_TRANSPARENT = 0x20, WS_EX_TOPMOST = 0x8, WS_EX_TOOLWINDOW = 0x80, WS_EX_NOACTIVATE = 0x08000000;
    private const uint WDA_EXCLUDEFROMCAPTURE = 0x11, ULW_ALPHA = 0x2;
    private const byte AC_SRC_ALPHA = 0x1;
    private const int SW_HIDE = 0, SW_SHOWNOACTIVATE = 4;
    private const int SM_XVIRTUALSCREEN = 76, SM_YVIRTUALSCREEN = 77, SM_CXVIRTUALSCREEN = 78, SM_CYVIRTUALSCREEN = 79;

    [StructLayout(LayoutKind.Sequential)]
    private struct WNDCLASSEXW
    {
        public uint cbSize, style;
        public delegate* unmanaged<nint, uint, nint, nint, nint> lpfnWndProc;
        public int cbClsExtra, cbWndExtra;
        public nint hInstance, hIcon, hCursor, hbrBackground;
        public char* lpszMenuName, lpszClassName;
        public nint hIconSm;
    }

    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct SIZE { public int cx, cy; }
    [StructLayout(LayoutKind.Sequential)] private struct BLENDFUNCTION { public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat; }

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16)] private static partial nint GetModuleHandleW(string? name);
    [LibraryImport("user32.dll")] private static partial ushort RegisterClassExW(WNDCLASSEXW* wc);
    [LibraryImport("user32.dll")] private static partial nint CreateWindowExW(uint exStyle, char* className, char* windowName, uint style,
        int x, int y, int w, int h, nint parent, nint menu, nint instance, nint param);
    [LibraryImport("user32.dll")] private static partial nint DefWindowProcW(nint hwnd, uint msg, nint wParam, nint lParam);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool DestroyWindow(nint hwnd);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool ShowWindow(nint hwnd, int cmd);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool IsWindowVisible(nint hwnd);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool SetWindowDisplayAffinity(nint hwnd, uint affinity);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool UpdateLayeredWindow(nint hwnd, nint screenDc,
        POINT* position, SIZE* size, nint sourceDc, POINT* sourcePosition, uint colorKey, BLENDFUNCTION* blend, uint flags);
    [LibraryImport("user32.dll")] private static partial int GetSystemMetrics(int index);
    [LibraryImport("user32.dll")] private static partial nint GetDC(nint hwnd);
    [LibraryImport("user32.dll")] private static partial int ReleaseDC(nint hwnd, nint dc);
    [LibraryImport("gdi32.dll")] private static partial nint CreateCompatibleDC(nint dc);
    [LibraryImport("gdi32.dll")] private static partial nint SelectObject(nint dc, nint obj);
    [LibraryImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool DeleteObject(nint obj);
    [LibraryImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool DeleteDC(nint dc);
}
