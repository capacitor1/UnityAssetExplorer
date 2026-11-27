namespace UnityAssetExplorer.Core.Assets.Common;

/// <summary>Unity's little-endian, least-significant-bit-first packed vectors.</summary>
internal ref struct PackedBitReader(ReadOnlySpan<byte> data)
{
    private readonly ReadOnlySpan<byte> _data = data;
    private long _bitOffset;
    public long BitOffset { get => _bitOffset; set => _bitOffset = value; }
    public uint Read(int bits)
    {
        if (bits is < 0 or > 32 || _bitOffset < 0 || bits > (long)_data.Length * 8 - _bitOffset)
            throw new InvalidDataException("Packed vector is truncated or has an invalid bit width.");
        uint result = 0;
        var written = 0;
        while (written < bits)
        {
            var index = (int)(_bitOffset >> 3);
            var shift = (int)(_bitOffset & 7);
            var count = Math.Min(bits - written, 8 - shift);
            result |= (uint)((_data[index] >> shift) & ((1 << count) - 1)) << written;
            written += count;
            _bitOffset += count;
        }
        return result;
    }
}
