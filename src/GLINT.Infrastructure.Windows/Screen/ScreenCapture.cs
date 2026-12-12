using System.Runtime.InteropServices;
using GLINT.Core.AI;
using GLINT.Core.Voice;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace GLINT.Infrastructure.Windows.Screen;

/// <summary>
/// Captures what the user sees on the monitor they're working on (the foreground window's, else the cursor's): a GDI copy
/// of the composed screen, downscaled and JPEG-encoded to keep tokens and upload size small. Windows marked
/// excluded-from-capture (GLINT's orb and pointers) don't appear.
/// </summary>
public sealed partial class ScreenCapture : IScreenCapture
{
    /// <summary>Longest edge sent to the model; larger buys little accuracy for a lot of tokens.</summary>
    internal const int MaxEdge = 1600;

    public async Task<ScreenShot?> CaptureScreenAsync(CancellationToken ct = default)
    {
        // Pixels are grabbed before the first await so the image matches the moment of the request.
        var pixels = Grab(out var r);
        if (pixels is null) return null;
        int width = r.Right - r.Left, height = r.Bottom - r.Top;
        return new ScreenShot(await EncodeAsync(pixels, width, height, ct).ConfigureAwait(false), r.Left, r.Top, width, height);
    }

    private static byte[]? Grab(out RECT r)
    {
        r = default;
        var hwnd = GetForegroundWindow();
        var monitor = hwnd != 0 && !IsIconic(hwnd) ? MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST)
            : GetCursorPos(out var cursor) ? MonitorFromPoint(cursor, MONITOR_DEFAULTTONEAREST) : 0;
        var monitorInfo = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (monitor == 0 || !GetMonitorInfoW(monitor, ref monitorInfo)) return null;
        r = monitorInfo.rcMonitor;
        int width = r.Right - r.Left, height = r.Bottom - r.Top;
        if (width < 16 || height < 16) return null;

        var screen = GetDC(0);
        var memory = CreateCompatibleDC(screen);
        var bitmap = CreateCompatibleBitmap(screen, width, height);
        try
        {
            var old = SelectObject(memory, bitmap);
            var copied = BitBlt(memory, 0, 0, width, height, screen, r.Left, r.Top, SRCCOPY | CAPTUREBLT);
            SelectObject(memory, old);
            if (!copied) return null;

            var pixels = new byte[width * height * 4];
            var info = new BITMAPINFOHEADER
            {
                biSize = Marshal.SizeOf<BITMAPINFOHEADER>(), biWidth = width, biHeight = -height, // negative = top-down rows
                biPlanes = 1, biBitCount = 32
            };
            return GetDIBits(memory, bitmap, 0, (uint)height, pixels, ref info, 0) == height ? pixels : null;
        }
        finally
        {
            DeleteObject(bitmap);
            DeleteDC(memory);
            _ = ReleaseDC(0, screen);
        }
    }

    private static async Task<ImagePart> EncodeAsync(byte[] bgra, int width, int height, CancellationToken ct)
    {
        using var stream = new InMemoryRandomAccessStream();
        var quality = new BitmapPropertySet { ["ImageQuality"] = new BitmapTypedValue(0.8f, global::Windows.Foundation.PropertyType.Single) };
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.JpegEncoderId, stream, quality).AsTask(ct).ConfigureAwait(false);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, (uint)width, (uint)height, 96, 96, bgra);
        var scale = Math.Min(1.0, (double)MaxEdge / Math.Max(width, height));
        if (scale < 1)
        {
            encoder.BitmapTransform.ScaledWidth = (uint)Math.Max(1, Math.Round(width * scale));
            encoder.BitmapTransform.ScaledHeight = (uint)Math.Max(1, Math.Round(height * scale));
            encoder.BitmapTransform.InterpolationMode = BitmapInterpolationMode.Fant;
        }
        await encoder.FlushAsync().AsTask(ct).ConfigureAwait(false);

        var jpeg = new byte[stream.Size];
        stream.Seek(0);
        await using var read = stream.AsStreamForRead();
        await read.ReadExactlyAsync(jpeg, ct).ConfigureAwait(false);
        return new ImagePart(jpeg, "image/jpeg");
    }

    private const uint MONITOR_DEFAULTTONEAREST = 2;
    private const uint SRCCOPY = 0x00CC0020, CAPTUREBLT = 0x40000000;

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO { public int cbSize; public RECT rcMonitor, rcWork; public uint dwFlags; }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public int biSize, biWidth, biHeight;
        public short biPlanes, biBitCount;
        public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant;
    }

    [LibraryImport("user32.dll")] private static partial nint GetForegroundWindow();
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool IsIconic(nint hwnd);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetCursorPos(out POINT point);
    [LibraryImport("user32.dll")] private static partial nint MonitorFromPoint(POINT point, uint flags);
    [LibraryImport("user32.dll")] private static partial nint MonitorFromWindow(nint hwnd, uint flags);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetMonitorInfoW(nint monitor, ref MONITORINFO info);
    [LibraryImport("user32.dll")] private static partial nint GetDC(nint hwnd);
    [LibraryImport("user32.dll")] private static partial int ReleaseDC(nint hwnd, nint dc);
    [LibraryImport("gdi32.dll")] private static partial nint CreateCompatibleDC(nint dc);
    [LibraryImport("gdi32.dll")] private static partial nint CreateCompatibleBitmap(nint dc, int width, int height);
    [LibraryImport("gdi32.dll")] private static partial nint SelectObject(nint dc, nint obj);
    [LibraryImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool BitBlt(nint dest, int x, int y, int w, int h, nint src, int sx, int sy, uint rop);
    [LibraryImport("gdi32.dll")] private static partial int GetDIBits(nint dc, nint bitmap, uint start, uint lines, [Out] byte[] bits, ref BITMAPINFOHEADER info, uint usage);
    [LibraryImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool DeleteObject(nint obj);
    [LibraryImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool DeleteDC(nint dc);
}
