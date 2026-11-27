using UnityAssetExplorer.Core.IO;

namespace UnityAssetExplorer.Core.Preview;

/// <summary>A small read window for preview formatting; callers serialize access.</summary>
internal sealed class PreviewByteWindow(IRandomAccessSource source, int size = 64 << 10)
{
    private readonly byte[] _buffer = new byte[size];
    private long _offset = -1;
    private int _count;

    public void Read(long offset, Span<byte> destination)
    {
        SourceGuard.ValidateRange(offset, destination.Length, source.Length);
        while (!destination.IsEmpty)
        {
            if (offset < _offset || offset >= _offset + _count) Load(offset);
            var index = (int)(offset - _offset);
            var count = Math.Min(destination.Length, _count - index);
            _buffer.AsSpan(index, count).CopyTo(destination);
            destination = destination[count..];
            offset += count;
        }
    }

    private void Load(long offset)
    {
        // Commit the window state only after the read succeeds; a failed read must not look loaded.
        var windowOffset = offset / _buffer.Length * _buffer.Length;
        var count = (int)Math.Min(_buffer.Length, source.Length - windowOffset);
        source.ReadExactly(windowOffset, _buffer.AsSpan(0, count));
        _offset = windowOffset;
        _count = count;
    }
}
