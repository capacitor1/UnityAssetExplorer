namespace UnityAssetExplorer.Core.IO;

/// <summary>
/// A single-owner read-ahead window over another source. Intended for sequential metadata scans
/// (for example measuring the units of a concatenated container): consecutive small reads are
/// served from one larger read instead of issuing one device request per header. It does not own
/// the inner source and is not thread-safe; give each scanning worker its own instance.
/// The window size is an I/O strategy, not a data limit: requests larger than the window go
/// straight to the inner source.
/// </summary>
internal sealed class SequentialWindowSource : IRandomAccessSource
{
    private readonly IRandomAccessSource _inner;
    private readonly byte[] _window;
    private long _windowStart = -1;
    private int _valid;

    public SequentialWindowSource(IRandomAccessSource inner, int windowSize)
    {
        ArgumentNullException.ThrowIfNull(inner);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(windowSize);
        _inner = inner;
        _window = new byte[windowSize];
    }

    public string Name => _inner.Name;
    public long Length => _inner.Length;

    public int Read(long offset, Span<byte> destination)
    {
        SourceGuard.ValidateRead(offset, destination.Length, Length);
        if (destination.IsEmpty) return 0;
        if (destination.Length > _window.Length) return _inner.Read(offset, destination);
        if (_windowStart < 0 || offset < _windowStart ||
            offset - _windowStart > _valid - destination.Length)
        {
            _windowStart = offset;
            _valid = (int)Math.Min(_window.Length, Length - offset);
            _inner.ReadExactly(offset, _window.AsSpan(0, _valid));
        }

        _window.AsSpan((int)(offset - _windowStart), destination.Length).CopyTo(destination);
        return destination.Length;
    }

    public ValueTask<int> ReadAsync(long offset, Memory<byte> destination, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(Read(offset, destination.Span));
    }

    public IRandomAccessSource Slice(long offset, long length, string? name = null)
        => new SourceSlice(this, offset, length, name);

    /// <summary>Views are not owners; the caller owns the inner source.</summary>
    public void Dispose()
    {
    }
}
