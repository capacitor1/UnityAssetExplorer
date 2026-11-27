using System.Runtime.InteropServices;

namespace UnityAssetExplorer.Native.Runtime;

/// <summary>Windows working-set trim used only after a large operation has fully finished.</summary>
public static partial class ProcessMemory
{
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetProcessWorkingSetSize(nint process, nint minimum, nint maximum);

    [LibraryImport("kernel32.dll")]
    private static partial nint GetCurrentProcess();

    /// <summary>
    /// Asks Windows to page out unused resident pages. Failure is non-fatal: the managed GC has
    /// already released the objects, and the OS may choose not to trim under memory pressure.
    /// </summary>
    public static bool TrimWorkingSet()
    {
        try
        {
            return SetProcessWorkingSetSize(GetCurrentProcess(), -1, -1);
        }
        catch (Exception)
        {
            return false;
        }
    }
}
