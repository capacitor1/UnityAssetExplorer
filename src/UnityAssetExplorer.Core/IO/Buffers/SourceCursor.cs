using System.Buffers;
using System.Buffers.Binary;
using System.Text;

namespace UnityAssetExplorer.Core.IO.Buffers;

/// <summary>
/// A bounds-checked cursor over an <see cref="IRandomAccessSource"/> window. Unlike
/// <see cref="ByteCursor"/> it does not require the whole object to be resident.
/// </summary>
public sealed class SourceCursor
{
    private readonly IRandomAccessSource _source;
    private readonly long _baseOffset;
    private readonly long _length;
    private readonly byte[]? _buffer;
    private readonly CancellationToken _cancellationToken;
    private long _bufferStart = -1;
    private int _bufferLength;
    private long _position;

    public SourceCursor(IRandomAccessSource source, long offset, long length,
        ByteOrder order = ByteOrder.LittleEndian, int bufferSize = 0, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        SourceGuard.ValidateRange(offset, length, source.Length);

        _source = source;
        _baseOffset = offset;
        _length = length;
        _cancellationToken = cancellationToken;
        Order = order;
        ArgumentOutOfRangeException.ThrowIfNegative(bufferSize);
        _buffer = bufferSize == 0 ? null : new byte[bufferSize];
    }

    public ByteOrder Order { get; set; }

    public long Position
    {
        get => _position;
        set
        {
            if (value < 0 || value > _length)
            {
                throw new InvalidDataException($"Cursor position 0x{value:X} is outside 0x{_length:X}.");
            }

            _position = value;
        }
    }

    public long Length => _length;

    public long Remaining => _length - _position;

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

    public void Skip(long count)
    {
        EnsureAvailable(count);
        _position += count;
    }

    public byte ReadByte()
    {
        Span<byte> buffer = stackalloc byte[1];
        ReadExactly(buffer);
        return buffer[0];
    }

    public bool ReadBoolean() => ReadByte() != 0;

    public ushort ReadUInt16()
    {
        Span<byte> buffer = stackalloc byte[2];
        ReadExactly(buffer);
        return Order == ByteOrder.LittleEndian
            ? BinaryPrimitives.ReadUInt16LittleEndian(buffer)
            : BinaryPrimitives.ReadUInt16BigEndian(buffer);
    }

    public short ReadInt16() => unchecked((short)ReadUInt16());

    public uint ReadUInt32()
    {
        Span<byte> buffer = stackalloc byte[4];
        ReadExactly(buffer);
        return Order == ByteOrder.LittleEndian
            ? BinaryPrimitives.ReadUInt32LittleEndian(buffer)
            : BinaryPrimitives.ReadUInt32BigEndian(buffer);
    }

    public int ReadInt32() => unchecked((int)ReadUInt32());

    public ulong ReadUInt64()
    {
        Span<byte> buffer = stackalloc byte[8];
        ReadExactly(buffer);
        return Order == ByteOrder.LittleEndian
            ? BinaryPrimitives.ReadUInt64LittleEndian(buffer)
            : BinaryPrimitives.ReadUInt64BigEndian(buffer);
    }

    public long ReadInt64() => unchecked((long)ReadUInt64());

    public float ReadSingle() => BitConverter.Int32BitsToSingle(ReadInt32());

    public void ReadExactly(Span<byte> destination)
    {
        _cancellationToken.ThrowIfCancellationRequested();
        EnsureAvailable(destination.Length);
        if (_buffer is not null && destination.Length <= _buffer.Length)
        {
            if (_bufferStart < 0 || _position < _bufferStart ||
                _position - _bufferStart > _bufferLength - destination.Length)
            {
                _bufferStart = _position;
                _bufferLength = (int)Math.Min(_buffer.Length, Remaining);
                _source.ReadExactly(_baseOffset + _position, _buffer.AsSpan(0, _bufferLength));
            }

            _buffer.AsSpan((int)(_position - _bufferStart), destination.Length).CopyTo(destination);
            _position += destination.Length;
            return;
        }

        _source.ReadExactly(_baseOffset + _position, destination);
        _position += destination.Length;
    }

    /// <summary>Validates a serialized count against its actual byte window, before any allocation.</summary>
    public void ValidateCount(long count, long minimumElementBytes = 1, long trailingBytes = 0)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(minimumElementBytes);
        ArgumentOutOfRangeException.ThrowIfNegative(trailingBytes);
        if (count < 0 || trailingBytes > Remaining ||
            (minimumElementBytes != 0 && count > (Remaining - trailingBytes) / minimumElementBytes))
        {
            throw new InvalidDataException(
                $"Count {count} at 0x{Position:X} cannot fit the remaining payload " +
                $"({Remaining} bytes, minimum stride {minimumElementBytes}, trailing bytes {trailingBytes}).");
        }
    }

    /// <summary>Reads and validates a count; this is a format check, not a software quota.</summary>
    public int ReadCount(long minimumElementBytes = 1, long trailingBytes = 0)
    {
        var count = ReadInt32();
        ValidateCount(count, minimumElementBytes, trailingBytes);
        return count;
    }

    public byte[] ReadBytes(int count)
    {
        EnsureAvailable(count);
        var result = new byte[ArrayCapacity.Length(count)];
        ReadExactly(result);
        return result;
    }

    /// <summary>Advances over a lazy, non-owning slice without materializing the field's bytes.</summary>
    public IRandomAccessSource ReadSlice(long count, string? name = null)
    {
        _cancellationToken.ThrowIfCancellationRequested();
        EnsureAvailable(count);
        var slice = _source.Slice(_baseOffset + _position, count, name);
        _position += count;
        return slice;
    }

    public string ReadStringToNull()
    {
        var remaining = Remaining;
        if (remaining <= 0)
        {
            throw new InvalidDataException("Unterminated string within the input window.");
        }

        var chunk = ArrayPool<byte>.Shared.Rent(4096);
        char[]? chars = null;
        try
        {
            Decoder? decoder = null;
            StringBuilder? text = null;
            long scanned = 0;
            while (scanned < remaining)
            {
                _cancellationToken.ThrowIfCancellationRequested();
                var count = (int)Math.Min(chunk.Length, remaining - scanned);
                _source.ReadExactly(_baseOffset + _position + scanned, chunk.AsSpan(0, count));
                var terminator = chunk.AsSpan(0, count).IndexOf((byte)0);
                var usable = terminator >= 0 ? terminator : count;
                if (decoder is null)
                {
                    if (terminator >= 0)
                    {
                        // The common one-block case needs no decoder, StringBuilder or second read.
                        _position += scanned + usable + 1;
                        return usable == 0 ? string.Empty : Encoding.UTF8.GetString(chunk.AsSpan(0, usable));
                    }

                    decoder = Encoding.UTF8.GetDecoder();
                    chars = ArrayPool<char>.Shared.Rent(Encoding.UTF8.GetMaxCharCount(chunk.Length));
                    text = new StringBuilder();
                }

                var written = decoder.GetChars(chunk.AsSpan(0, usable), chars!, flush: terminator >= 0);
                text!.Append(chars.AsSpan(0, written));
                if (terminator >= 0)
                {
                    _position += scanned + usable + 1;
                    return text.ToString();
                }

                scanned += count;
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(chunk);
            if (chars is not null) ArrayPool<char>.Shared.Return(chars);
        }

        throw new InvalidDataException("Unterminated string within the input window.");
    }

    /// <summary>
    /// Reads a Unity "aligned string": int32 length, UTF-8 bytes, then 4-byte alignment.
    /// </summary>
    public string ReadAlignedString()
    {
        var length = ReadInt32();
        EnsureAvailable(length);
        var value = ReadUtf8(length);
        Align(4);
        return value;
    }

    private string ReadUtf8(long length)
    {
        EnsureAvailable(length);
        if (length == 0) return string.Empty;
        if (length <= 1024)
        {
            Span<byte> bytes = stackalloc byte[(int)length];
            ReadExactly(bytes);
            return Encoding.UTF8.GetString(bytes);
        }

        var input = ArrayPool<byte>.Shared.Rent(16 << 10);
        var chars = ArrayPool<char>.Shared.Rent(Encoding.UTF8.GetMaxCharCount(input.Length));
        try
        {
            var decoder = Encoding.UTF8.GetDecoder();
            var text = new StringBuilder();
            while (length > 0)
            {
                var count = (int)Math.Min(input.Length, length);
                ReadExactly(input.AsSpan(0, count));
                length -= count;
                var written = decoder.GetChars(input.AsSpan(0, count), chars, flush: length == 0);
                text.Append(chars.AsSpan(0, written));
            }

            return text.ToString();
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(input);
            ArrayPool<char>.Shared.Return(chars);
        }
    }

    private void EnsureAvailable(long count)
    {
        if (count < 0 || count > _length - _position)
        {
            throw new InvalidDataException(
                $"Read 0x{count:X} at 0x{_position:X} exceeds window length 0x{_length:X}.");
        }
    }
}
