using System.Runtime.InteropServices;
using GLINT.Core.Voice;
using Windows.ApplicationModel.DataTransfer;

namespace GLINT.App.Shell;

/// <summary>WinRT clipboard. Call on the UI thread.</summary>
internal sealed class AppClipboard : IClipboard
{
    public bool TrySetText(string text)
    {
        try
        {
            var package = new DataPackage();
            package.SetText(text);
            Clipboard.SetContent(package);
            Clipboard.Flush(); // keep it available even after GLINT exits
            return true;
        }
        catch (COMException) { return false; } // another app holds the clipboard open
    }
}
