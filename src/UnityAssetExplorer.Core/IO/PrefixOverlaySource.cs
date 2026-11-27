namespace UnityAssetExplorer.Core.IO;

/// <summary>Immutable replacement prefix over a borrowed random-access source; the tail is never copied.</summary>
public sealed class PrefixOverlaySource : IRandomAccessSource
{
    private readonly IRandomAccessSource _source;
    private readonly byte[] _prefix;
    public PrefixOverlaySource(IRandomAccessSource source, ReadOnlySpan<byte> prefix)
    {
        ArgumentNullException.ThrowIfNull(source);
        SourceGuard.ValidateRange(0, prefix.Length, source.Length);
        _source = source; _prefix = prefix.ToArray();
    }

    /// <summary>Takes ownership of an already-owned prefix array instead of copying it again.</summary>
    internal PrefixOverlaySource(IRandomAccessSource source, byte[] ownedPrefix)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(ownedPrefix);
        SourceGuard.ValidateRange(0, ownedPrefix.Length, source.Length);
        _source = source; _prefix = ownedPrefix;
    }
    public string Name => _source.Name;
    public long Length => _source.Length;
    public int Read(long offset, Span<byte> destination)
    {
        SourceGuard.ValidateRange(offset, 0, Length);
        var size = (int)Math.Min(destination.Length, Length - offset); var copied = 0;
        if (offset < _prefix.Length)
        {
            copied = (int)Math.Min(size, _prefix.Length - offset);
            _prefix.AsSpan((int)offset, copied).CopyTo(destination);
        }
        return copied == size ? copied : copied + _source.Read(offset + copied, destination.Slice(copied, size - copied));
    }
    public async ValueTask<int> ReadAsync(long offset, Memory<byte> destination, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested(); SourceGuard.ValidateRange(offset, 0, Length);
        var size = (int)Math.Min(destination.Length, Length - offset); var copied = 0;
        if (offset < _prefix.Length)
        {
            copied = (int)Math.Min(size, _prefix.Length - offset); _prefix.AsMemory((int)offset, copied).CopyTo(destination);
        }
        return copied == size ? copied : copied + await _source.ReadAsync(offset + copied, destination.Slice(copied, size - copied), cancellationToken).ConfigureAwait(false);
    }
    public IRandomAccessSource Slice(long offset, long length, string? name = null) => new SourceSlice(this, offset, length, name);
    public void Dispose()
    {
        // Neither the borrowed parent nor the immutable byte array is an owned handle.
    }
}
