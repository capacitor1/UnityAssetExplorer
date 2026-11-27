using System.Buffers.Binary;
using System.Buffers;
using System.IO.Compression;

namespace UnityAssetExplorer.Core.Assets.Texture2D;

/// <summary>Minimal streaming PNG writer for RGBA32 data (no System.Drawing dependency).</summary>
public static class PngWriter
{
    private static readonly byte[] Signature = [137, 80, 78, 71, 13, 10, 26, 10];

    private static readonly uint[] CrcTable = BuildCrcTable();

    public static void Write(string path, ReadOnlySpan<byte> rgba, int width, int height,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        using var output = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16);
        Write(output, rgba, width, height, cancellationToken);
    }

    /// <summary>Writes PNG bytes to an existing stream; the stream is not owned or closed.</summary>
    public static void Write(Stream output, ReadOnlySpan<byte> rgba, int width, int height,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(output);
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);

        if (rgba.Length < (long)width * height * 4)
        {
            throw new ArgumentException("RGBA buffer is smaller than width * height * 4.", nameof(rgba));
        }

        output.Write(Signature);

        Span<byte> header = stackalloc byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, width);
        BinaryPrimitives.WriteInt32BigEndian(header[4..], height);
        header[8] = 8; // bit depth
        header[9] = 6; // RGBA
        header[10] = 0; // deflate
        header[11] = 0; // adaptive filtering
        header[12] = 0; // no interlace
        WriteChunk(output, "IHDR"u8, header);

        using (var chunks = new IdatChunkStream(output))
        using (var zlib = new ZLibStream(chunks, CompressionLevel.Optimal, leaveOpen: true))
        {
            var rowBytes = checked(width * 4);
            Span<byte> filter = stackalloc byte[1]; filter.Clear();
            for (var y = 0; y < height; y++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                zlib.Write(filter); // filter: none
                zlib.Write(rgba.Slice(y * rowBytes, rowBytes));
            }
        }
        WriteChunk(output, "IEND"u8, ReadOnlySpan<byte>.Empty);
    }

    /// <summary>IDAT chunk boundaries are an I/O strategy, never an image-size limit.</summary>
    private sealed class IdatChunkStream(Stream output) : Stream
    {
        private readonly byte[] _buffer = ArrayPool<byte>.Shared.Rent(1 << 16);
        private int _used;
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));
        public override void Write(ReadOnlySpan<byte> bytes)
        {
            while (!bytes.IsEmpty)
            {
                var count = Math.Min(_buffer.Length - _used, bytes.Length);
                bytes[..count].CopyTo(_buffer.AsSpan(_used)); _used += count; bytes = bytes[count..];
                if (_used == _buffer.Length) Flush();
            }
        }
        public override void Flush()
        { if (_used > 0) { WriteChunk(output, "IDAT"u8, _buffer.AsSpan(0, _used)); _used = 0; } }
        protected override void Dispose(bool disposing)
        {
            if (disposing)
            { try { Flush(); } finally { ArrayPool<byte>.Shared.Return(_buffer); } }
            base.Dispose(disposing);
        }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }

    private static void WriteChunk(Stream output, ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
    {
        Span<byte> length = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(length, data.Length);
        output.Write(length);
        output.Write(type);
        output.Write(data);

        var crc = Crc32(type, 0xFFFF_FFFF);
        crc = Crc32(data, crc) ^ 0xFFFF_FFFF;
        BinaryPrimitives.WriteUInt32BigEndian(length, crc);
        output.Write(length);
    }

    private static uint Crc32(ReadOnlySpan<byte> data, uint crc)
    {
        foreach (var value in data)
        {
            crc = CrcTable[(crc ^ value) & 0xFF] ^ (crc >> 8);
        }

        return crc;
    }

    private static uint[] BuildCrcTable()
    {
        var table = new uint[256];
        for (var n = 0u; n < 256; n++)
        {
            var c = n;
            for (var k = 0; k < 8; k++)
            {
                c = (c & 1) != 0 ? 0xEDB8_8320 ^ (c >> 1) : c >> 1;
            }

            table[n] = c;
        }

        return table;
    }
}
