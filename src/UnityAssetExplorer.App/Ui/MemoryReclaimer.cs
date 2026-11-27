using UnityAssetExplorer.Native.Runtime;

namespace UnityAssetExplorer.App.Ui;

/// <summary>
/// Reclaims managed memory after a large operation. Normal mode only runs the managed GC;
/// aggressive mode additionally asks Windows to trim the process working set. This is a
/// response to temporary decode buffers, not a cache/data limit.
/// </summary>
internal static class MemoryReclaimer
{
    public static void Reclaim(bool aggressive)
    {
        // Two passes release finalizable wrappers (bitmaps/fonts/native handles) before the
        // compacting pass. The OS trim is optional and never affects correctness.
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        GC.WaitForPendingFinalizers();
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        if (aggressive) ProcessMemory.TrimWorkingSet();
    }
}
