namespace UnityAssetExplorer.Core.IO;

/// <summary>
/// Read-only source over a resident byte array. Used for already-materialized metadata tables,
/// preview text, and decoded narrow samples where the bytes are inherently small; no bundle or
/// asset payload is materialized through this type. The source owns the array once constructed.
/// </summary>
public sealed class MemorySource : IRandomAccessSource
{
    private byte[]? _buffer;
    private readonly int _length;

    public MemorySource(byte[] buffer, int length, string name)
    {
        ArgumentNullException.ThrowIfNull(buffer);

        if (length < 0 || length > buffer.Length)
        {
            throw new ArgumentOutOfRangeException(nameof(length));
        }

        _buffer = buffer;
        _length = length;
        Name = name;
    }

    public string Name { get; }

    public long Length => _buffer is null
        ? throw new ObjectDisposedException(nameof(MemorySource))
        : _length;

    public int Read(long offset, Span<byte> destination)
    {
        var buffer = _buffer ?? throw new ObjectDisposedException(nameof(MemorySource));
        SourceGuard.ValidateRead(offset, destination.Length, _length);

        var count = (int)Math.Min(destination.Length, _length - offset);
        buffer.AsSpan((int)offset, count).CopyTo(destination);
        return count;
    }

    public ValueTask<int> ReadAsync(long offset, Memory<byte> destination, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(Read(offset, destination.Span));
    }

    public IRandomAccessSource Slice(long offset, long length, string? name = null)
        => new SourceSlice(this, offset, length, name);

    public void Dispose()
    {
        _buffer = null;
    }
}
