using System.Runtime.InteropServices;
using System.Windows;

namespace PcHeatMonitor.App.Ui;

/// <summary>
/// The clipboard, text only (task 14: copy chat messages, paste a key). Another program can hold the clipboard for a
/// moment (COMException), so both sides retry briefly and never throw. Nothing read or written here is logged.
/// </summary>
public static class ClipboardText
{
    public static bool TrySet(string text)
    {
        for (var i = 0; i < 5; i++)
        {
            try { Clipboard.SetText(text); return true; }
            catch (COMException) { Thread.Sleep(40); }
            catch (ExternalException) { Thread.Sleep(40); }
        }
        Services.Log.Warn("Couldn't copy to the clipboard (another program is using it).");
        return false;
    }

    public static string? TryGet()
    {
        for (var i = 0; i < 5; i++)
        {
            try { return Clipboard.ContainsText() ? Clipboard.GetText() : null; }
            catch (COMException) { Thread.Sleep(40); }
            catch (ExternalException) { Thread.Sleep(40); }
        }
        return null;
    }
}
