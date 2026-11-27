namespace UnityAssetExplorer.Core.IO.Cache;

/// <summary>
/// A stable, cache-owned token from the configured write-lane pool. It owns no handles and needs no
/// disposal. Bind it for an awaited worker scope, or pass it to CreateWriteStream explicitly.
/// </summary>
public sealed class CacheWriteLane
{
    internal CacheWriteLane(TempCache cache, int index)
    {
        Cache = cache;
        Index = index;
    }

    internal TempCache Cache { get; }
    /// <summary>Zero-based index within the owning cache's fixed lane pool.</summary>
    public int Index { get; }
}
