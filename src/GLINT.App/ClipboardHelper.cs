using Windows.ApplicationModel.DataTransfer;

namespace GLINT.App;

internal static class ClipboardHelper
{
    public static void CopyText(string text)
    {
        var package = new DataPackage { RequestedOperation = DataPackageOperation.Copy };
        package.SetText(text);
        Clipboard.SetContent(package);
    }
}
