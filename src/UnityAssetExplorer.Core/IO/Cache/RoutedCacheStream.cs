namespace UnityAssetExplorer.Core.IO.Cache;

/// <summary>
/// One complete decoded intermediate is always written to the session VFS extent. Nothing is
/// retained on the managed heap: only metadata and file handles stay resident. This is deliberate:
/// large games decode tens of gigabytes of bundle data, and keeping that data in managed memory
/// makes the CLR heap (not the OS page cache) the bottleneck.
/// This is a single-owner writer; its lane is captured at construction.
/// </summary>
internal sealed class RoutedCacheStream(TempCache cache, string prefix, long? expectedLength = null,
    CancellationToken cancellationToken = default) : Stream
{
    private readonly CacheWriteLane _writeLane = cache.GetCurrentWriteLane();
    private readonly long? _expectedLength = expectedLength;
    private Stream? _disk;
    private long _length;
    private bool _completed;
    private int _disposed;
    private bool _failed;

    public override bool CanRead => false;
    public override bool CanSeek => false;
    public override bool CanWrite => !_completed && Volatile.Read(ref _disposed) == 0 && !_failed && !cache.IsDisposed;
    public override long Length => _length;
    public override long Position { get => _length; set => throw new NotSupportedException(); }
    public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

    public override void Write(ReadOnlySpan<byte> bytes)
    {
        ValidateWritable();
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var next = checked(_length + bytes.Length);
            EnsureDisk();
            _disk!.Write(bytes);
            _length = next;
        }
        catch { _failed = true; throw; }
    }

    private void ValidateWritable()
    {
        ObjectDisposedException.ThrowIf(_completed || Volatile.Read(ref _disposed) != 0, this);
        if (_failed) throw new InvalidOperationException("The cache intermediate failed and cannot be completed.");
    }

    private void EnsureDisk()
    {
        if (_disk is not null) return;
        var key = cache.CreateKey(prefix);
        _disk = cache.CreateWriteStream(key, _writeLane, bufferSize: 64 << 10,
            expectedLength: _expectedLength, cancellationToken: cancellationToken);
    }

    public IRandomAccessSource Complete()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        if (_completed) throw new InvalidOperationException("Cache intermediate is already complete.");
        if (_failed) throw new InvalidOperationException("The cache intermediate failed and cannot be completed.");
        IRandomAccessSource? source = null;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            EnsureDisk();
            _disk!.Dispose();
            cancellationToken.ThrowIfCancellationRequested();
            source = cache.OpenWriteSource(_disk);
            _disk = null;
            _completed = true;
            return source;
        }
        catch
        {
            _failed = true;
            source?.Dispose();
            if (_disk is not null) cache.RemoveWriteStream(_disk);
            throw;
        }
    }

    public override void Flush()
    {
        ValidateWritable();
        try { cancellationToken.ThrowIfCancellationRequested(); _disk?.Flush(); }
        catch { _failed = true; throw; }
    }

    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        => WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override async ValueTask WriteAsync(ReadOnlyMemory<byte> bytes, CancellationToken cancellationToken = default)
    {
        ValidateWritable();
        try
        {
            using var linked = LinkCancellation(cancellationToken, out var effective);
            effective.ThrowIfCancellationRequested();
            var next = checked(_length + bytes.Length);
            EnsureDisk();
            await _disk!.WriteAsync(bytes, effective).ConfigureAwait(false);
            _length = next;
        }
        catch { _failed = true; throw; }
    }

    public override async Task FlushAsync(CancellationToken cancellationToken)
    {
        ValidateWritable();
        try
        {
            using var linked = LinkCancellation(cancellationToken, out var effective);
            effective.ThrowIfCancellationRequested();
            if (_disk is not null) await _disk.FlushAsync(effective).ConfigureAwait(false);
        }
        catch { _failed = true; throw; }
    }

    private CancellationTokenSource? LinkCancellation(CancellationToken requested, out CancellationToken effective)
    {
        if (!cancellationToken.CanBeCanceled || requested == cancellationToken)
        {
            effective = requested;
            return null;
        }
        if (!requested.CanBeCanceled)
        {
            effective = cancellationToken;
            return null;
        }
        var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, requested);
        effective = linked.Token;
        return linked;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            // Every release runs even if an earlier one fails: a skipped writer disposal would
            // leave the cache entry marked as writing and pin its block until cache disposal.
            if (!_completed && _disk is not null)
            {
                // Unregister by writer identity before disposal. An external Remove/reused key
                // must not let this unfinished/failed writer erase a newer registration.
                try { cache.RemoveWriteStream(_disk); } catch { }
            }
            try { _disk?.Dispose(); } catch { }
            _disk = null;
        }
        base.Dispose(disposing);
    }

    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
}
