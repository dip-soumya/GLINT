using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using GLINT.Core.Assistant;
using GLINT.Core.Focus;
using GLINT.Core.Memory;
using GLINT.Core.Settings;
using GLINT.Core.Voice;
using GLINT.Infrastructure.Windows.Screen;
using Microsoft.UI.Dispatching;

namespace GLINT.App.Shell;

/// <summary>
/// GLINT as a little sparkle that rides along beside the mouse pointer and shows what GLINT is doing (listening, thinking,
/// speaking, working). When GLINT points at something it flies over there with a label, then glides back. It never takes
/// clicks or focus, stays out of GLINT's own screenshots, hides for fullscreen games and dims while nobody's around.
/// Plain Win32 layered window (a WinUI window can't be click-through and see-through). Use from the UI thread.
/// </summary>
internal sealed unsafe partial class CompanionCursor
{
    private static readonly TimeSpan Frame = TimeSpan.FromMilliseconds(16);
    private const float Follow = 0.42f, Glide = 0.16f; // share of the remaining distance covered per frame
    private static readonly TimeSpan MinDwell = TimeSpan.FromSeconds(2.4);
    private const double RestingFrame = 0.05;
    /// <summary>Room the sparkle and its glow need past its centre before an edge, in DIPs.</summary>
    private const float EdgeRoomDip = 26;

    private readonly ISettingsStore _settings;
    private readonly FocusService _focus;
    private readonly IUserPresence _presence;
    private readonly IForegroundWatcher _foreground;
    private readonly DispatcherQueueTimer _timer;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly nint _hwnd;
    private readonly Queue<ScreenPoint> _points = new();

    private CompanionMood _mood = CompanionMood.Idle;
    private double _moodSince;
    private double _level;
    private float _x = float.NaN, _y;
    private ScreenPoint? _pointing;
    private double _pointingUntil;
    private bool _wanted, _hiddenForFullscreen;
    private double _nextAmbient, _nextTopmost, _lastDraw;
    private double? _focusLeft;
    private byte _alpha = 255;

    public CompanionCursor(DispatcherQueue dispatcher, IAssistantActivity activity, ISettingsStore settings, FocusService focus,
        IUserPresence presence, IForegroundWatcher foreground)
    {
        (_settings, _focus, _presence, _foreground) = (settings, focus, presence, foreground);
        _timer = dispatcher.CreateTimer();
        _timer.Interval = Frame;
        _timer.Tick += (_, _) => Tick();

        var instance = GetModuleHandleW(null);
        fixed (char* name = ClassName)
        {
            var wc = new WNDCLASSEXW { cbSize = (uint)sizeof(WNDCLASSEXW), lpfnWndProc = &WndProc, hInstance = instance, lpszClassName = name };
            RegisterClassExW(&wc); // fails harmlessly if already registered
            _hwnd = CreateWindowExW(WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_TOPMOST | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE,
                name, name, WS_POPUP, 0, 0, 1, 1, 0, 0, instance, 0);
        }
        if (_hwnd != 0) SetWindowDisplayAffinity(_hwnd, WDA_EXCLUDEFROMCAPTURE);
        activity.StateChanged += (_, state) => dispatcher.TryEnqueue(() => SetMood(MoodOf(state)));
    }

    public void Show()
    {
        _wanted = true;
        if (_hwnd == 0) return;
        _x = float.NaN; // appear at the pointer rather than flying in from where it was last
        _timer.Start();
    }

    public void Hide()
    {
        _wanted = false;
        _timer.Stop();
        if (_hwnd != 0) ShowWindow(_hwnd, SW_HIDE);
    }

    /// <summary>Mic loudness 0–1 while listening; safe to call from any thread via the dispatcher.</summary>
    public void ShowMicLevel(float level) => _level = level > _level ? level : _level * 0.8 + level * 0.2; // rise fast, fall slowly

    /// <summary>Flies to each point in turn, showing its label, then comes back to the pointer.</summary>
    public void PointAt(IReadOnlyList<ScreenPoint> points)
    {
        _points.Clear();
        foreach (var p in points) _points.Enqueue(p);
        _pointing = null;
        _pointingUntil = 0;
    }

    public void StopPointing()
    {
        _points.Clear();
        _pointing = null;
    }

    public void Destroy()
    {
        Hide();
        if (_hwnd != 0) DestroyWindow(_hwnd);
    }

    internal static CompanionMood MoodOf(AssistantState state) => state switch
    {
        AssistantState.Listening => CompanionMood.Listening,
        AssistantState.Thinking => CompanionMood.Thinking,
        AssistantState.Responding => CompanionMood.Speaking,
        AssistantState.Executing => CompanionMood.Acting,
        AssistantState.AwaitingApproval => CompanionMood.Waiting,
        AssistantState.Completed => CompanionMood.Done,
        AssistantState.Error => CompanionMood.Problem,
        _ => CompanionMood.Idle
    };

    private void SetMood(CompanionMood mood)
    {
        if (mood == _mood) return;
        _mood = mood;
        _moodSince = _clock.Elapsed.TotalSeconds;
        if (mood != CompanionMood.Listening) _level = 0;
    }

    private void Tick()
    {
        var now = _clock.Elapsed.TotalSeconds;
        if (now >= _nextAmbient) Ambient(now);
        if (!_wanted || _hiddenForFullscreen || !GetCursorPos(out var cursor)) return;

        // Done and Problem are moments, not states: settle back to idle on our own.
        if (_mood is CompanionMood.Done && now - _moodSince > 2.5 || _mood is CompanionMood.Problem && now - _moodSince > 5) SetMood(CompanionMood.Idle);

        var scale = ScaleAt(cursor.X, cursor.Y);
        float targetX, targetY, ease;
        if (NextPoint(now) is { } point)
        {
            // Sit just beside the spot, so the spot itself stays visible.
            (targetX, targetY, ease) = (point.X + 12 * (float)scale, point.Y + 12 * (float)scale, Glide);
        }
        else
        {
            // Below-right of the pointer; above or to the left of it near the screen's bottom or right edge, so it never
            // hangs off-screen (seen live with the pointer near the taskbar).
            var screen = MonitorRect(cursor.X, cursor.Y);
            float dx = CompanionRenderer.CursorOffsetXDip * (float)scale, dy = CompanionRenderer.CursorOffsetYDip * (float)scale;
            var room = EdgeRoomDip * (float)scale;
            targetX = cursor.X + dx + room > screen.R ? cursor.X - dx * 0.75f : cursor.X + dx;
            targetY = cursor.Y + dy + room > screen.B ? cursor.Y - dy * 0.45f : cursor.Y + dy;
            ease = Follow;
        }
        if (float.IsNaN(_x)) (_x, _y) = (targetX, targetY);
        else (_x, _y) = (_x + (targetX - _x) * ease, _y + (targetY - _y) * ease);

        // Resting (idle, settled, nothing to point at): the twinkle only needs a few frames a second.
        var resting = _mood == CompanionMood.Idle && _pointing is null && Math.Abs(targetX - _x) < 0.5f && Math.Abs(targetY - _y) < 0.5f;
        if (resting && now - _lastDraw < RestingFrame) return;
        _lastDraw = now;

        using var bitmap = CompanionRenderer.Render(new CompanionFrame(_mood, now, now - _moodSince, _level, _focusLeft, _pointing?.Label is { Length: > 0 } l ? l : null), scale);
        var anchor = CompanionRenderer.AnchorDip * scale;
        Draw(bitmap, (int)Math.Round(_x - anchor), (int)Math.Round(_y - anchor));
        if (now >= _nextTopmost)
        {
            // Other always-on-top windows (the taskbar, video players) can end up above it; take the top spot back.
            _nextTopmost = now + 2;
            SetWindowPos(_hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
        }
    }

    /// <summary>The point being shown right now, moving on to the next once it has had its moment.</summary>
    private ScreenPoint? NextPoint(double now)
    {
        if (_pointing is not null && now < _pointingUntil) return _pointing;
        if (!_points.TryDequeue(out var next)) return _pointing = null;
        _pointing = next;
        _pointingUntil = now + MinDwell.TotalSeconds + next.Label.Length * 0.04;
        return next;
    }

    /// <summary>Focus ring, game mode and dozing: cheap checks, twice a second.</summary>
    private void Ambient(double now)
    {
        _nextAmbient = now + 0.5;
        var s = _settings.Current;
        _focusLeft = _focus.Current?.Remaining(DateTimeOffset.Now);
        var fullscreen = s.GameMode && _foreground.Current()?.IsFullscreen == true;
        if (fullscreen != _hiddenForFullscreen)
        {
            _hiddenForFullscreen = fullscreen;
            if (fullscreen) ShowWindow(_hwnd, SW_HIDE);
        }
        var hour = DateTime.Now.Hour;
        var night = s.QuietFromHour != s.QuietUntilHour && (s.QuietFromHour < s.QuietUntilHour
            ? hour >= s.QuietFromHour && hour < s.QuietUntilHour
            : hour >= s.QuietFromHour || hour < s.QuietUntilHour);
        var dozing = _mood == CompanionMood.Idle && (_presence.IdleTime >= OrbWindow.DozeAfter || (night && _presence.IdleTime >= TimeSpan.FromMinutes(1)));
        _alpha = dozing ? (byte)90 : (byte)255;
    }

    private void Draw(Bitmap bitmap, int x, int y)
    {
        var screenDc = GetDC(0);
        var memDc = CreateCompatibleDC(screenDc);
        var hBitmap = bitmap.GetHbitmap(Color.FromArgb(0)); // keeps the alpha channel
        var old = SelectObject(memDc, hBitmap);
        try
        {
            var position = new POINT { X = x, Y = y };
            var size = new SIZE { cx = bitmap.Width, cy = bitmap.Height };
            var source = new POINT();
            var blend = new BLENDFUNCTION { BlendOp = 0, SourceConstantAlpha = _alpha, AlphaFormat = AC_SRC_ALPHA };
            UpdateLayeredWindow(_hwnd, screenDc, &position, &size, memDc, &source, 0, &blend, ULW_ALPHA);
        }
        finally
        {
            SelectObject(memDc, old);
            DeleteObject(hBitmap);
            DeleteDC(memDc);
            _ = ReleaseDC(0, screenDc);
        }
        if (!IsWindowVisible(_hwnd)) ShowWindow(_hwnd, SW_SHOWNOACTIVATE);
    }

    /// <summary>The whole monitor under the pointer (not just the work area: the pointer can be over the taskbar).</summary>
    private static RECT MonitorRect(int x, int y)
    {
        var info = new MONITORINFO { cbSize = (uint)sizeof(MONITORINFO) };
        return GetMonitorInfoW(MonitorFromPoint(new POINT { X = x, Y = y }, MONITOR_DEFAULTTONEAREST), &info)
            ? info.rcMonitor : new RECT { L = int.MinValue / 2, T = int.MinValue / 2, R = int.MaxValue / 2, B = int.MaxValue / 2 };
    }

    /// <summary>DPI scale of the monitor under the pointer, so the sparkle is the same size on every display.</summary>
    private static double ScaleAt(int x, int y)
    {
        var monitor = MonitorFromPoint(new POINT { X = x, Y = y }, MONITOR_DEFAULTTONEAREST);
        return GetDpiForMonitor(monitor, 0, out var dpi, out _) == 0 && dpi > 0 ? dpi / 96.0 : 1.0;
    }

    [UnmanagedCallersOnly]
    private static nint WndProc(nint hwnd, uint msg, nint wParam, nint lParam) => DefWindowProcW(hwnd, msg, wParam, lParam);

    private const string ClassName = "GLINT.CompanionCursor";
    private const uint WS_POPUP = 0x80000000;
    private const uint WS_EX_LAYERED = 0x80000, WS_EX_TRANSPARENT = 0x20, WS_EX_TOPMOST = 0x8, WS_EX_TOOLWINDOW = 0x80, WS_EX_NOACTIVATE = 0x08000000;
    private const uint WDA_EXCLUDEFROMCAPTURE = 0x11, ULW_ALPHA = 0x2, MONITOR_DEFAULTTONEAREST = 2;
    private const uint SWP_NOSIZE = 0x1, SWP_NOMOVE = 0x2, SWP_NOACTIVATE = 0x10;
    private static readonly nint HWND_TOPMOST = -1;
    private const byte AC_SRC_ALPHA = 0x1;
    private const int SW_HIDE = 0, SW_SHOWNOACTIVATE = 4;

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
    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int L, T, R, B; }
    [StructLayout(LayoutKind.Sequential)] private struct MONITORINFO { public uint cbSize; public RECT rcMonitor, rcWork; public uint dwFlags; }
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
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetCursorPos(out POINT point);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool SetWindowPos(nint hwnd, nint after, int x, int y, int cx, int cy, uint flags);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool SetWindowDisplayAffinity(nint hwnd, uint affinity);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool UpdateLayeredWindow(nint hwnd, nint screenDc,
        POINT* position, SIZE* size, nint sourceDc, POINT* sourcePosition, uint colorKey, BLENDFUNCTION* blend, uint flags);
    [LibraryImport("user32.dll")] private static partial nint MonitorFromPoint(POINT point, uint flags);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetMonitorInfoW(nint monitor, MONITORINFO* info);
    [LibraryImport("shcore.dll")] private static partial int GetDpiForMonitor(nint monitor, int type, out uint dpiX, out uint dpiY);
    [LibraryImport("user32.dll")] private static partial nint GetDC(nint hwnd);
    [LibraryImport("user32.dll")] private static partial int ReleaseDC(nint hwnd, nint dc);
    [LibraryImport("gdi32.dll")] private static partial nint CreateCompatibleDC(nint dc);
    [LibraryImport("gdi32.dll")] private static partial nint SelectObject(nint dc, nint obj);
    [LibraryImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool DeleteObject(nint obj);
    [LibraryImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool DeleteDC(nint dc);
}
