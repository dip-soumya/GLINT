using System.Runtime.InteropServices;
using GLINT.Core.Agent;

namespace GLINT.Infrastructure.Windows.Control;

/// <summary>
/// Asks with a topmost Yes/No box. The agent waits for the answer, so it can never click "Yes" itself;
/// "No" is the default button. Cancelling (talk key) closes the box as a "No".
/// </summary>
public sealed partial class MessageBoxApproval : IActionApproval
{
    private const string Title = "GLINT needs your OK";

    public async Task<bool> ConfirmAsync(string action, CancellationToken ct = default)
    {
        var answer = Task.Factory.StartNew(
            () => MessageBoxW(0, action + "\n\nPress the talk key instead to stop GLINT.", Title,
                MB_YESNO | MB_ICONQUESTION | MB_DEFBUTTON2 | MB_TOPMOST | MB_SETFOREGROUND) == IDYES,
            CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        try { return await answer.WaitAsync(ct); }
        catch (OperationCanceledException)
        {
            if (FindWindowW("#32770", Title) is var box and not 0) PostMessageW(box, WM_COMMAND, IDNO, 0);
            throw;
        }
    }

    private const uint MB_YESNO = 0x4, MB_ICONQUESTION = 0x20, MB_DEFBUTTON2 = 0x100, MB_SETFOREGROUND = 0x10000, MB_TOPMOST = 0x40000;
    private const int IDYES = 6, IDNO = 7;
    private const uint WM_COMMAND = 0x111;

    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int MessageBoxW(nint hwnd, string text, string caption, uint type);

    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint FindWindowW(string className, string title);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PostMessageW(nint hwnd, uint msg, nint wParam, nint lParam);
}
