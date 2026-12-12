using System.Runtime.InteropServices;
using Windows.ApplicationModel.DataTransfer;

namespace GLINT.App.Shell;

/// <summary>
/// Reads the text selected in whatever app has focus by sending it Ctrl+C, then puts the previous clipboard
/// text back. Windows has no universal "get selection" API; this is the approach that works in nearly every app.
/// Must run on the UI thread (WinRT clipboard).
/// </summary>
internal static partial class SelectionGrabber
{
    private static readonly TimeSpan CopyTimeout = TimeSpan.FromMilliseconds(600);

    /// <summary>The selected text, or null when nothing was selected (the clipboard didn't change).</summary>
    public static async Task<string?> CopySelectionAsync()
    {
        string? previous = null;
        try
        {
            var before = Clipboard.GetContent();
            if (before.Contains(StandardDataFormats.Text)) previous = await before.GetTextAsync();
        }
        catch (COMException) { /* clipboard busy/locked by another app: carry on without restoring */ }

        var sequence = GetClipboardSequenceNumber();
        if (!SendCopy()) return null;
        var deadline = Environment.TickCount64 + (long)CopyTimeout.TotalMilliseconds;
        while (GetClipboardSequenceNumber() == sequence)
        {
            if (Environment.TickCount64 > deadline) return null;
            await Task.Delay(20);
        }
        await Task.Delay(30); // let the source app finish writing every format

        string? selected = null;
        try
        {
            var content = Clipboard.GetContent();
            if (content.Contains(StandardDataFormats.Text)) selected = await content.GetTextAsync();
            if (previous is not null)
            {
                var restore = new DataPackage();
                restore.SetText(previous);
                Clipboard.SetContent(restore);
            }
        }
        catch (COMException) { }
        return string.IsNullOrWhiteSpace(selected) ? null : selected;
    }

    /// <summary>
    /// The user is still holding the hotkey (e.g. Ctrl+Alt+X), so the target would see Ctrl+Alt+C. Release the
    /// non-Ctrl modifiers first (no Alt menu pops up: another key was pressed while Alt was down), then tap Ctrl+C.
    /// </summary>
    private static unsafe bool SendCopy()
    {
        Span<INPUT> inputs = stackalloc INPUT[10];
        var n = 0;
        foreach (var vk in (ReadOnlySpan<ushort>)[VK_MENU, VK_SHIFT, VK_LWIN, VK_RWIN])
            if (NativeMethods.IsKeyDown(vk)) inputs[n++] = Key(vk, up: true);
        var ctrlHeld = NativeMethods.IsKeyDown(VK_CONTROL);
        if (!ctrlHeld) inputs[n++] = Key(VK_CONTROL, up: false);
        inputs[n++] = Key(VK_C, up: false);
        inputs[n++] = Key(VK_C, up: true);
        if (!ctrlHeld) inputs[n++] = Key(VK_CONTROL, up: true);
        // Fails (0 sent) when the focused app runs as administrator: Windows blocks input into it.
        fixed (INPUT* p = inputs) return SendInput((uint)n, p, sizeof(INPUT)) == n;
    }

    private static INPUT Key(ushort vk, bool up) => new() { type = INPUT_KEYBOARD, ki = new KEYBDINPUT { wVk = vk, dwFlags = up ? KEYEVENTF_KEYUP : 0 } };

    private const uint INPUT_KEYBOARD = 1, KEYEVENTF_KEYUP = 0x2;
    private const ushort VK_SHIFT = 0x10, VK_CONTROL = 0x11, VK_MENU = 0x12, VK_C = 0x43, VK_LWIN = 0x5B, VK_RWIN = 0x5C;

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public nint dwExtraInfo; }

    /// <summary>INPUT is a tagged union; MOUSEINPUT (the largest member) sets its size. Offsets are for 64-bit (x64/ARM64 only).</summary>
    [StructLayout(LayoutKind.Explicit)]
    private struct INPUT
    {
        [FieldOffset(0)] public uint type;
        [FieldOffset(8)] public KEYBDINPUT ki;
        [FieldOffset(8)] public MOUSEINPUT mi;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public nint dwExtraInfo; }

    [LibraryImport("user32.dll")] private static unsafe partial uint SendInput(uint count, INPUT* inputs, int size);
    [LibraryImport("user32.dll")] private static partial uint GetClipboardSequenceNumber();
}
