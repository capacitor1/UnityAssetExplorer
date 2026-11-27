namespace UnityAssetExplorer.Core.IO;

/// <summary>A private, non-owning stream cursor for managed codecs that require Stream.</summary>
public sealed class SourceReadStream(IRandomAccessSource source, CancellationToken streamCancellation = default) : Stream
{
    private long _position;
    public override bool CanRead => true;
    public override bool CanSeek => true;
    public override bool CanWrite => false;
    public override long Length => source.Length;
    public override long Position
    {
        get => _position;
        set
        {
            SourceGuard.ValidateRange(value, 0, Length);
            _position = value;
        }
    }
    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
    public override int Read(Span<byte> buffer)
    {
        streamCancellation.ThrowIfCancellationRequested();
        var read = source.Read(_position, buffer[..(int)Math.Min(buffer.Length, Length - _position)]);
        _position += read;
        return read;
    }
    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        using var linked = LinkCancellation(cancellationToken, out var effective);
        effective.ThrowIfCancellationRequested();
        var count = (int)Math.Min(buffer.Length, Length - _position);
        if (count == 0) return 0;
        var read = await source.ReadAsync(_position, buffer[..count], effective).ConfigureAwait(false);
        _position += read;
        return read;
    }

    private CancellationTokenSource? LinkCancellation(CancellationToken requested, out CancellationToken effective)
    {
        if (!streamCancellation.CanBeCanceled || requested == streamCancellation)
        {
            effective = requested;
            return null;
        }
        if (!requested.CanBeCanceled)
        {
            effective = streamCancellation;
            return null;
        }
        var linked = CancellationTokenSource.CreateLinkedTokenSource(streamCancellation, requested);
        effective = linked.Token;
        return linked;
    }
    public override long Seek(long offset, SeekOrigin origin)
    {
        Position = checked(offset + (origin switch
        {
            SeekOrigin.Begin => 0, SeekOrigin.Current => Position, SeekOrigin.End => Length,
            _ => throw new ArgumentOutOfRangeException(nameof(origin)),
        }));
        return Position;
    }
    public override void Flush() { }
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
