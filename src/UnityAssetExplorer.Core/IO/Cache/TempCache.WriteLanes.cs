namespace UnityAssetExplorer.Core.IO.Cache;

public sealed partial class TempCache
{
    private readonly AsyncLocal<WriteLaneScope?> _writeLaneScope = new();

    /// <summary>Returns a stable token from the configured pool; this does not create a physical file.</summary>
    public CacheWriteLane CreateWriteLane(int index)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if ((uint)index >= (uint)_writeLanes.Length) throw new ArgumentOutOfRangeException(nameof(index));
        return _writeLanes[index].Token;
    }

    /// <summary>
    /// Binds a worker to a lane across awaits/ExecutionContext flow. The worker owns this scope and
    /// disposes nested scopes in reverse order, after awaiting its children. No thread IDs are used.
    /// </summary>
    public IDisposable EnterWriteLane(int index) => EnterWriteLane(CreateWriteLane(index));

    /// <summary>Binds a cache-owned lane token for an awaited worker scope; restores the previous binding.</summary>
    public IDisposable EnterWriteLane(CacheWriteLane lane)
    {
        ValidateLane(lane);
        var scope = new WriteLaneScope(this, lane, _writeLaneScope.Value);
        _writeLaneScope.Value = scope;
        return scope;
    }

    internal CacheWriteLane GetCurrentWriteLane()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return _writeLaneScope.Value?.Lane ?? _writeLanes[0].Token;
    }

    private void ValidateLane(CacheWriteLane lane)
    {
        ArgumentNullException.ThrowIfNull(lane);
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!ReferenceEquals(lane.Cache, this))
            throw new ArgumentException("The write lane belongs to a different cache.", nameof(lane));
    }

    private sealed class WriteLaneState(TempCache cache, int index)
    {
        public CacheWriteLane Token { get; } = new(cache, index);
        public Block? AppendBlock;
    }

    private sealed class WriteLaneScope(TempCache cache, CacheWriteLane lane, WriteLaneScope? previous) : IDisposable
    {
        private bool _disposed;
        public CacheWriteLane Lane { get; } = lane;

        public void Dispose()
        {
            if (_disposed) return;
            if (!ReferenceEquals(cache._writeLaneScope.Value, this))
                throw new InvalidOperationException("Write-lane scopes must be disposed in reverse order by their owning worker.");
            cache._writeLaneScope.Value = previous;
            _disposed = true;
        }
    }
}
