namespace UnityAssetExplorer.Core.IO.Cache;

/// <summary>
/// A player-facing single physical file that coexists with the block/extent cache inside the same
/// session directory. It exists only for backends that cannot read an extent through
/// <see cref="IRandomAccessSource"/> (audio/video media elements). The file is deleted when the
/// lease or the owning cache is disposed.
/// </summary>
public sealed class TempCacheFile : IDisposable
{
    private readonly TempCache _cache;
    private int _disposed;

    internal TempCacheFile(TempCache cache, string path)
    {
        _cache = cache;
        Path = path;
    }

    public string Path { get; }

    /// <summary>Creates/truncates the physical file; close this stream before handing the path to a player.</summary>
    public FileStream CreateWriteStream(int bufferSize = 1 << 16)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        return new FileStream(Path, FileMode.Create, FileAccess.Write, FileShare.Read, bufferSize);
    }

    public FileStream OpenRead(int bufferSize = 1 << 16)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        return new FileStream(Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _cache.ReleaseFile(this);
    }
}
