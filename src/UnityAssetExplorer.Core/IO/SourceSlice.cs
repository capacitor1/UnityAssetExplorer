namespace UnityAssetExplorer.Core.IO;

/// <summary>
/// A zero-copy view over a parent <see cref="IRandomAccessSource"/>.
/// </summary>
/// <remarks>
/// A slice never owns or disposes its parent. The owner of the root source controls the
/// lifetime of every view created from it.
/// </remarks>
public sealed class SourceSlice : IRandomAccessSource
{
    private readonly IRandomAccessSource _parent;
    private readonly long _offset;
    private readonly string _nameBase;
    private readonly long _nameOffset;

    public SourceSlice(IRandomAccessSource parent, long offset, long length, string? name = null)
    {
        ArgumentNullException.ThrowIfNull(parent);
        SourceGuard.ValidateRange(offset, length, parent.Length);

        // Collapse only offset views, never transforms. Long concatenated-container chains must
        // not grow the read call stack or retain a new copy of all earlier slice names each time.
        if (parent is SourceSlice slice)
        {
            _parent = slice._parent;
            _offset = checked(slice._offset + offset);
            _nameBase = name ?? slice._nameBase;
            _nameOffset = name is null ? checked(slice._nameOffset + offset) : 0;
        }
        else
        {
            _parent = parent;
            _offset = offset;
            _nameBase = name ?? parent.Name;
            _nameOffset = name is null ? offset : 0;
        }
        Length = length;
        Name = name ?? $"{_nameBase}[0x{_nameOffset:X}+0x{length:X}]";
    }

    public string Name { get; }

    public long Length { get; }

    /// <summary>Storage this view was cut from; a slice never holds another slice as its parent.</summary>
    internal IRandomAccessSource ParentSource => _parent;

    /// <summary>Byte offset of this view inside <see cref="ParentSource"/>.</summary>
    internal long ParentOffset => _offset;

    public int Read(long offset, Span<byte> destination)
    {
        SourceGuard.ValidateRead(offset, destination.Length, Length);
        return _parent.Read(_offset + offset, destination);
    }

    public ValueTask<int> ReadAsync(long offset, Memory<byte> destination, CancellationToken cancellationToken = default)
    {
        SourceGuard.ValidateRead(offset, destination.Length, Length);
        return _parent.ReadAsync(_offset + offset, destination, cancellationToken);
    }

    public IRandomAccessSource Slice(long offset, long length, string? name = null)
        => new SourceSlice(this, offset, length, name);

    public void Dispose()
    {
        // Views are not owners. See the type-level remark.
    }
}
