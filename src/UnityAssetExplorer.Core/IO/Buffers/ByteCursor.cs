using System.Buffers.Binary;
using System.Text;

namespace UnityAssetExplorer.Core.IO.Buffers;

public enum ByteOrder
{
    LittleEndian,
    BigEndian,
}

/// <summary>
/// A bounds-checked cursor over a byte span. No shared mutable stream position.
/// </summary>
public ref struct ByteCursor
{
    private readonly ReadOnlySpan<byte> _data;
    private int _position;

    public ByteCursor(ReadOnlySpan<byte> data, ByteOrder order = ByteOrder.LittleEndian)
    {
        _data = data;
        _position = 0;
        Order = order;
    }

    public ByteOrder Order { get; set; }

    public int Position
    {
        readonly get => _position;
        set
        {
            if ((uint)value > (uint)_data.Length)
            {
                throw new InvalidDataException($"Cursor position 0x{value:X} is outside 0x{_data.Length:X}.");
            }

            _position = value;
        }
    }

    public readonly int Length => _data.Length;

    public readonly int Remaining => _data.Length - _position;

    public void Align(int alignment)
    {
        if (alignment <= 1)
        {
            return;
        }

        var remainder = _position % alignment;
        if (remainder != 0)
        {
            Skip(alignment - remainder);
        }
    }

    public void Skip(int count)
    {
        EnsureAvailable(count);
        _position += count;
    }

    public byte ReadByte()
    {
        EnsureAvailable(1);
        return _data[_position++];
    }

    public bool ReadBoolean() => ReadByte() != 0;

    public ushort ReadUInt16()
    {
        EnsureAvailable(2);
        var span = _data.Slice(_position, 2);
        _position += 2;
        return Order == ByteOrder.LittleEndian
            ? BinaryPrimitives.ReadUInt16LittleEndian(span)
            : BinaryPrimitives.ReadUInt16BigEndian(span);
    }

    public short ReadInt16() => unchecked((short)ReadUInt16());

    public uint ReadUInt32()
    {
        EnsureAvailable(4);
        var span = _data.Slice(_position, 4);
        _position += 4;
        return Order == ByteOrder.LittleEndian
            ? BinaryPrimitives.ReadUInt32LittleEndian(span)
            : BinaryPrimitives.ReadUInt32BigEndian(span);
    }

    public int ReadInt32() => unchecked((int)ReadUInt32());

    public ulong ReadUInt64()
    {
        EnsureAvailable(8);
        var span = _data.Slice(_position, 8);
        _position += 8;
        return Order == ByteOrder.LittleEndian
            ? BinaryPrimitives.ReadUInt64LittleEndian(span)
            : BinaryPrimitives.ReadUInt64BigEndian(span);
    }

    public long ReadInt64() => unchecked((long)ReadUInt64());

    public float ReadSingle()
    {
        var value = ReadUInt32();
        return BitConverter.Int32BitsToSingle(unchecked((int)value));
    }

    public ReadOnlySpan<byte> ReadBytes(int count)
    {
        EnsureAvailable(count);
        var span = _data.Slice(_position, count);
        _position += count;
        return span;
    }

    public string ReadStringToNull()
    {
        var remaining = _data[_position..];
        var terminator = remaining.IndexOf((byte)0);
        if (terminator < 0)
        {
            throw new InvalidDataException("Unterminated string.");
        }

        var bytes = remaining[..terminator];
        _position += terminator + 1;
        return Encoding.UTF8.GetString(bytes);
    }

    /// <summary>
    /// Reads a Unity "aligned string": int32 length, UTF-8 bytes, then 4-byte alignment.
    /// </summary>
    public string ReadAlignedString()
    {
        var length = ReadInt32();
        var value = Encoding.UTF8.GetString(ReadBytes(length));
        Align(4);
        return value;
    }

    private readonly void EnsureAvailable(int count)
    {
        if (count < 0 || count > _data.Length - _position)
        {
            throw new InvalidDataException(
                $"Read 0x{count:X} at 0x{_position:X} exceeds buffer length 0x{_data.Length:X}.");
        }
    }
}
