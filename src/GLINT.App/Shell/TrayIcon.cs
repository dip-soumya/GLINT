using System.Runtime.InteropServices;

namespace GLINT.App.Shell;

/// <summary>
/// Notification-area icon (WinUI 3 has none built in): left-click toggles the main window, right-click opens a menu.
/// Messages arrive through a subclass of an existing GLINT window, so no extra window is needed.
/// </summary>
internal sealed unsafe partial class TrayIcon
{
    public sealed record MenuItem(string Text, Action Invoke, Func<bool>? IsChecked = null);

    private const uint CallbackMessage = 0x8000 + 0x47; // WM_APP + n
    private const nuint HookId = 0x7E41;
    private const uint IconId = 1;

    private readonly nint _hwnd;
    private readonly nint _icon;
    private readonly string _tip;
    private readonly uint _taskbarCreated;
    private readonly Action _onClick;
    private readonly Func<IReadOnlyList<MenuItem?>> _menu; // null entries are separators
    private GCHandle _hook;

    public TrayIcon(nint hwnd, string iconPath, string tip, Action onClick, Func<IReadOnlyList<MenuItem?>> menu)
    {
        (_hwnd, _tip, _onClick, _menu) = (hwnd, tip, onClick, menu);
        _icon = LoadImageW(0, iconPath, IMAGE_ICON, GetSystemMetrics(SM_CXSMICON), GetSystemMetrics(SM_CYSMICON), LR_LOADFROMFILE);
        _taskbarCreated = RegisterWindowMessageW("TaskbarCreated");
        _hook = NativeMethods.HookMessages(hwnd, HookId, OnMessage);
        IsVisible = Add();
    }

    public bool IsVisible { get; private set; }

    public void ShowBalloon(string title, string text)
    {
        var data = NewData(NIF_INFO);
        Copy(title, data.szInfoTitle, 64);
        Copy(text, data.szInfo, 256);
        Shell_NotifyIconW(NIM_MODIFY, &data);
    }

    private bool Add()
    {
        var data = NewData(NIF_MESSAGE | NIF_ICON | NIF_TIP | NIF_SHOWTIP);
        return Shell_NotifyIconW(NIM_ADD, &data);
    }

    private NOTIFYICONDATAW NewData(uint flags)
    {
        var data = new NOTIFYICONDATAW
        {
            cbSize = (uint)sizeof(NOTIFYICONDATAW), hWnd = _hwnd, uID = IconId, uFlags = flags,
            uCallbackMessage = CallbackMessage, hIcon = _icon
        };
        Copy(_tip, data.szTip, 128);
        return data;
    }

    private static void Copy(string text, char* target, int capacity)
    {
        var n = Math.Min(text.Length, capacity - 1);
        text.AsSpan(0, n).CopyTo(new Span<char>(target, capacity));
        target[n] = '\0';
    }

    private bool OnMessage(uint msg, nint wParam, nint lParam)
    {
        if (msg == _taskbarCreated) { IsVisible = Add(); return false; } // Explorer restarted: re-add
        if (msg != CallbackMessage) return false;
        switch ((uint)lParam)
        {
            case WM_LBUTTONUP: _onClick(); break;
            case WM_RBUTTONUP: ShowMenu(); break;
        }
        return true;
    }

    private void ShowMenu()
    {
        var items = _menu();
        var menu = CreatePopupMenu();
        try
        {
            for (var i = 0; i < items.Count; i++)
            {
                if (items[i] is not { } item) { AppendMenuW(menu, MF_SEPARATOR, 0, null); continue; }
                AppendMenuW(menu, MF_STRING | (item.IsChecked?.Invoke() == true ? MF_CHECKED : 0), (nuint)(i + 1), item.Text);
            }
            NativeMethods.GetCursorPos(out var at);
            SetForegroundWindow(_hwnd); // required, or the menu won't close when clicking elsewhere
            var chosen = TrackPopupMenuEx(menu, TPM_RETURNCMD | TPM_RIGHTBUTTON | TPM_BOTTOMALIGN, at.X, at.Y, _hwnd, 0);
            PostMessageW(_hwnd, 0, 0, 0); // WM_NULL, per the TrackPopupMenu docs
            if (chosen > 0 && items[chosen - 1] is { } picked) picked.Invoke();
        }
        finally { DestroyMenu(menu); }
    }

    /// <summary>Removes the icon (call on exit, or a ghost icon lingers until hovered).</summary>
    public void Remove()
    {
        var data = NewData(0);
        Shell_NotifyIconW(NIM_DELETE, &data);
        NativeMethods.UnhookMessages(_hwnd, HookId);
        if (_hook.IsAllocated) _hook.Free();
        if (_icon != 0) DestroyIcon(_icon);
    }

    private const uint NIM_ADD = 0, NIM_MODIFY = 1, NIM_DELETE = 2;
    private const uint NIF_MESSAGE = 0x1, NIF_ICON = 0x2, NIF_TIP = 0x4, NIF_INFO = 0x10, NIF_SHOWTIP = 0x80;
    private const uint WM_LBUTTONUP = 0x0202, WM_RBUTTONUP = 0x0205;
    private const uint MF_STRING = 0x0, MF_CHECKED = 0x8, MF_SEPARATOR = 0x800;
    private const uint TPM_RIGHTBUTTON = 0x2, TPM_BOTTOMALIGN = 0x20, TPM_RETURNCMD = 0x100;
    private const uint IMAGE_ICON = 1, LR_LOADFROMFILE = 0x10;
    private const int SM_CXSMICON = 49, SM_CYSMICON = 50;

    [StructLayout(LayoutKind.Sequential)]
    private struct NOTIFYICONDATAW
    {
        public uint cbSize;
        public nint hWnd;
        public uint uID, uFlags, uCallbackMessage;
        public nint hIcon;
        public fixed char szTip[128];
        public uint dwState, dwStateMask;
        public fixed char szInfo[256];
        public uint uTimeoutOrVersion;
        public fixed char szInfoTitle[64];
        public uint dwInfoFlags;
        public Guid guidItem;
        public nint hBalloonIcon;
    }

    [LibraryImport("shell32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool Shell_NotifyIconW(uint message, NOTIFYICONDATAW* data);
    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)] private static partial nint LoadImageW(nint instance, string name, uint type, int cx, int cy, uint flags);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool DestroyIcon(nint icon);
    [LibraryImport("user32.dll")] private static partial int GetSystemMetrics(int index);
    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)] private static partial uint RegisterWindowMessageW(string name);
    [LibraryImport("user32.dll")] private static partial nint CreatePopupMenu();
    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool AppendMenuW(nint menu, uint flags, nuint id, string? text);
    [LibraryImport("user32.dll")] private static partial int TrackPopupMenuEx(nint menu, uint flags, int x, int y, nint hwnd, nint parameters);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool DestroyMenu(nint menu);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool SetForegroundWindow(nint hwnd);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool PostMessageW(nint hwnd, uint msg, nint wParam, nint lParam);
}
