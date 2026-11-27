namespace UnityAssetExplorer.Core.IO.Cache;

public sealed record CacheOptions
{
    public static CacheOptions Default { get; } = new();
    public string Root { get; init; } = Path.Combine(Path.GetTempPath(), "UnityAssetExplorer");
    /// <summary>Start a new block AFTER the current block exceeds this point. Entries are never split.</summary>
    public long DiskBlockRolloverSize { get; init; } = 1L << 30;
    /// <summary>
    /// Fixed pool of independently appending write lanes. Workers bind explicitly with
    /// <see cref="TempCache.EnterWriteLane(int)"/>; unbound calls keep using lane 0. Blocks are opened
    /// lazily, and rollover/interleaved growing writers may create further blocks in the same lane.
    /// This is a concurrency policy, not a limit on entries, files, or bytes.
    /// </summary>
    public int WriteLaneCount { get; init; } = Environment.ProcessorCount;
    /// <summary>
    /// Extra read-only handles opened lazily per disk block for concurrent reads (round-robin).
    /// <c>0</c> keeps every read on the block's primary handle. This is a concurrency policy, not a
    /// data quota: reads are never rejected when every handle is busy, and each block keeps just
    /// one primary writer handle.
    /// </summary>
    public int ReadStreamCount { get; init; } = 8;
    public bool DeleteSessionOnExit { get; init; } = true;
}
