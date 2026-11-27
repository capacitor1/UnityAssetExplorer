using UnityAssetExplorer.Core.IO;

namespace UnityAssetExplorer.Core.Games.Genshin.Containers;

/// <summary>Read-only XOR-pad transform over a borrowed random-access source; pad repeats from offset zero.</summary>
internal sealed class XorPadSource : IRandomAccessSource
{
    private readonly IRandomAccessSource _source;
    private readonly byte[] _pad;

    internal XorPadSource(IRandomAccessSource source, ReadOnlySpan<byte> pad)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (pad.IsEmpty) throw new InvalidDataException("XOR pad cannot be empty.");
        _source = source;
        _pad = pad.ToArray();
    }

    public string Name => _source.Name;

    public long Length => _source.Length;

    public int Read(long offset, Span<byte> destination)
    {
        SourceGuard.ValidateRead(offset, destination.Length, Length);
        var count = _source.Read(offset, destination);
        Transform(destination[..count], offset);
        return count;
    }

    public async ValueTask<int> ReadAsync(long offset, Memory<byte> destination, CancellationToken cancellationToken = default)
    {
        SourceGuard.ValidateRead(offset, destination.Length, Length);
        var count = await _source.ReadAsync(offset, destination, cancellationToken).ConfigureAwait(false);
        Transform(destination.Span[..count], offset);
        return count;
    }

    public IRandomAccessSource Slice(long offset, long length, string? name = null)
        => new SourceSlice(this, offset, length, name);

    public void Dispose()
    {
        // Borrowed parent; the pad is immutable and has no external handle.
    }

    private void Transform(Span<byte> bytes, long offset)
    {
        var padIndex = (int)(offset % _pad.Length);
        for (var i = 0; i < bytes.Length; i++)
        {
            bytes[i] ^= _pad[padIndex];
            if (++padIndex == _pad.Length) padIndex = 0;
        }
    }
}
