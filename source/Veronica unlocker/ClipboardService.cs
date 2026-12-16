using Windows.ApplicationModel.DataTransfer;

namespace VeronicaUnlocker;

internal static class ClipboardService
{
    internal static bool SetText(string text)
    {
        try
        {
            var package = new DataPackage();
            package.SetText(text);
            Clipboard.SetContent(package);
            Clipboard.Flush();
            return true;
        }
        catch
        {
            return false;
        }
    }
}
