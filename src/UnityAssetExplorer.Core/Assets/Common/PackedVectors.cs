// Packed-vector field order/bit semantics: AnimeStudio/AssetStudio (MIT). See THIRD-PARTY-NOTICES.md.
using UnityAssetExplorer.Core.IO.Buffers;

namespace UnityAssetExplorer.Core.Assets.Common;

public sealed class PackedFloatVector
{
    public uint NumItems { get; init; }
    public float Range { get; init; }
    public float Start { get; init; }
    public byte[] Data { get; init; } = [];
    public byte BitSize { get; init; }
    public static PackedFloatVector Read(ref SourceCursor cursor)
    {
        var count = cursor.ReadUInt32(); var range = cursor.ReadSingle(); var start = cursor.ReadSingle();
        var bytes = cursor.ReadCount(1, 1); var data = cursor.ReadBytes(bytes); cursor.Align(4);
        var width = cursor.ReadByte(); cursor.Align(4);
        if (width > 32 || (long)count * width > (long)data.Length * 8)
            throw new InvalidDataException("Packed float vector is truncated or has an invalid bit width.");
        return new() { NumItems = count, Range = range, Start = start, Data = data, BitSize = width };
    }
    public float[] UnpackFloats(int itemCountInChunk, int chunkStride, int start = 0, int numChunks = -1,
        CancellationToken cancellationToken = default)
    {
        if (itemCountInChunk <= 0 || chunkStride < (long)itemCountInChunk * 4 || start < 0 || BitSize > 32)
            throw new InvalidDataException("Packed float vector has an invalid stride/start/bit width.");
        var chunks = numChunks < 0 ? (long)NumItems / itemCountInChunk : numChunks;
        var count = checked(chunks * itemCountInChunk);
        if (start > NumItems || count > NumItems - start || ((long)start + count) * BitSize > (long)Data.Length * 8)
            throw new InvalidDataException("Packed float vector does not contain its declared values.");
        var values = new float[ArrayCapacity.Length(count)];
        var reader = new PackedBitReader(Data) { BitOffset = (long)start * BitSize };
        var mask = BitSize == 32 ? uint.MaxValue : BitSize == 0 ? 0u : (1u << BitSize) - 1;
        for (var i = 0; i < values.Length; i++)
        {
            if ((i & 1023) == 0) cancellationToken.ThrowIfCancellationRequested();
            values[i] = mask == 0 || Range == 0 ? Start : (float)(reader.Read(BitSize) / (double)mask * Range + Start);
        }
        return values;
    }
}

public sealed class PackedIntVector
{
    public uint NumItems { get; init; }
    public byte[] Data { get; init; } = [];
    public byte BitSize { get; init; }
    public static PackedIntVector Read(ref SourceCursor cursor)
    {
        var count = cursor.ReadUInt32(); var bytes = cursor.ReadCount(1, 1);
        var data = cursor.ReadBytes(bytes); cursor.Align(4); var width = cursor.ReadByte(); cursor.Align(4);
        if (width > 32 || (long)count * width > (long)data.Length * 8)
            throw new InvalidDataException("Packed integer vector is truncated or has an invalid bit width.");
        return new() { NumItems = count, Data = data, BitSize = width };
    }
    public int[] UnpackInts(CancellationToken cancellationToken = default)
    {
        if (BitSize > 32 || (long)NumItems * BitSize > (long)Data.Length * 8)
            throw new InvalidDataException("Packed integer vector is truncated or has an invalid bit width.");
        var values = new int[ArrayCapacity.Length(NumItems)]; var reader = new PackedBitReader(Data);
        for (var i = 0; i < values.Length; i++)
        {
            if ((i & 1023) == 0) cancellationToken.ThrowIfCancellationRequested();
            values[i] = unchecked((int)reader.Read(BitSize));
        }
        return values;
    }

    /// <summary>Unsigned values, preserving all 32 bits without a second conversion array.</summary>
    public uint[] UnpackUnsigned(CancellationToken cancellationToken = default)
    {
        if (BitSize > 32 || (long)NumItems * BitSize > (long)Data.Length * 8)
            throw new InvalidDataException("Packed integer vector is truncated or has an invalid bit width.");
        var values = new uint[ArrayCapacity.Length(NumItems)];
        var reader = new PackedBitReader(Data);
        for (var i = 0; i < values.Length; i++)
        {
            if ((i & 1023) == 0) cancellationToken.ThrowIfCancellationRequested();
            values[i] = reader.Read(BitSize);
        }
        return values;
    }
}
