using System.Runtime.InteropServices;

namespace UnityAssetExplorer.Native.Runtime;

/// <summary>
/// Minimal Win32 list-view helpers used by the GUI. Only what WinForms does not expose is here;
/// the control itself keeps its native behaviour and theme.
/// </summary>
public static partial class RuntimeInterop
{
    private const int LVM_SETITEMSPACING = 0x1000 + 51;

    [LibraryImport("user32.dll", EntryPoint = "SendMessageW")]
    private static partial nint SendMessage(nint hWnd, int msg, nint wParam, nint lParam);

    /// <summary>
    /// Sets the row spacing of a list-view control in physical pixels. Returns false when the
    /// window handle is not usable yet, so callers can retry after handle creation.
    /// </summary>
    public static bool SetListViewRowSpacing(nint handle, int height)
    {
        if (handle == 0 || height <= 0)
        {
            return false;
        }

        try
        {
            var result = SendMessage(handle, LVM_SETITEMSPACING, 0, height);
            return result != 0;
        }
        catch (Exception)
        {
            return false;
        }
    }
}
