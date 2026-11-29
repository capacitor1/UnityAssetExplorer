// Arknights private LZ4 block layout: AnimeStudio/LZ4/LZ4Ak.cs (MIT).
// Tokens swap the standard nibbles (low = literal length, high = match length) and the two-byte
// match offset is big-endian. The literal extension, +4 minimum match and overlap copy are stock.
using UnityAssetExplorer.Core.IO;
using UnityAssetExplorer.Core.IO.Buffers;

namespace UnityAssetExplorer.Core.Games.Arknights.Compression;

/// <summary>LZ4 block decoder for the Arknights storage-block variant.</summary>
internal static class ArknightsLz4Decoder
{
    /// <summary>Decodes one raw block into a destination that fits a CLR array.</summary>
    internal static int Decompress(ReadOnlySpan<byte> source, Span<byte> destination)
    {
        var sourceIndex = 0;
        var destinationIndex = 0;
        while (sourceIndex < source.Length)
        {
            var token = source[sourceIndex++];
            var literalLength = token & 0x0F;
            var matchLengthCode = (token >> 4) & 0x0F;

            if (literalLength == 15)
                literalLength = checked(literalLength + ReadExtendedLength(source, ref sourceIndex));
            if (literalLength > source.Length - sourceIndex || literalLength > destination.Length - destinationIndex)
                throw new InvalidDataException("Arknights LZ4 literal run exceeds source or destination.");
            source.Slice(sourceIndex, literalLength).CopyTo(destination[destinationIndex..]);
            sourceIndex += literalLength;
            destinationIndex += literalLength;
            if (sourceIndex >= source.Length) break;

            if (source.Length - sourceIndex < 2)
                throw new InvalidDataException("Truncated Arknights LZ4 match offset.");
            var matchOffset = (source[sourceIndex] << 8) | source[sourceIndex + 1];
            sourceIndex += 2;
            if (matchOffset == 0 || matchOffset > destinationIndex)
                throw new InvalidDataException($"Invalid Arknights LZ4 match offset {matchOffset}.");

            var matchLength = matchLengthCode;
            if (matchLength == 15)
                matchLength = checked(matchLength + ReadExtendedLength(source, ref sourceIndex));
            matchLength = checked(matchLength + 4);
            if (matchLength > destination.Length - destinationIndex)
                throw new InvalidDataException("Arknights LZ4 match exceeds destination.");
            destinationIndex += CopyMatch(destination, destinationIndex, matchOffset, matchLength);
        }

        return destinationIndex;
    }

    /// <summary>
    /// Streaming decode for a block that cannot fit one CLR array. Matches are served from a
    /// 64 KiB history ring, so the declared output length is never used as an allocation size.
    /// </summary>
    internal static void Decompress(IRandomAccessSource source, Stream output, long decodedLength,
        CancellationToken cancellationToken = default)
    {
        const int Window = 1 << 16;
        var history = new byte[Window];
        var historyCount = 0;
        var historyAt = 0;
        var cursor = new SourceCursor(source, 0, source.Length, bufferSize: 1 << 16,
            cancellationToken: cancellationToken);
        var scratch = new byte[Window];
        long produced = 0;

        void Emit(ReadOnlySpan<byte> bytes)
        {
            if (bytes.Length > decodedLength - produced)
                throw new InvalidDataException("Arknights LZ4 output exceeds its declared length.");
            output.Write(bytes);
            produced += bytes.Length;
            if (bytes.Length >= Window)
            {
                bytes[^Window..].CopyTo(history);
                historyAt = 0;
                historyCount = Window;
                return;
            }

            var first = Math.Min(bytes.Length, Window - historyAt);
            bytes[..first].CopyTo(history.AsSpan(historyAt));
            if (first < bytes.Length) bytes[first..].CopyTo(history);
            historyAt = (historyAt + bytes.Length) & (Window - 1);
            historyCount = Math.Min(Window, historyCount + bytes.Length);
        }

        while (cursor.Remaining > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var token = cursor.ReadByte();
            var literalLength = token & 0x0F;
            if (literalLength == 15)
            {
                int extra;
                do
                {
                    extra = cursor.ReadByte();
                    literalLength = checked(literalLength + extra);
                }
                while (extra == 0xFF);
            }

            if (literalLength > 0)
            {
                if (literalLength > cursor.Remaining)
                    throw new InvalidDataException("Arknights LZ4 literal run exceeds the block.");
                var remaining = literalLength;
                while (remaining > 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var take = Math.Min(scratch.Length, remaining);
                    cursor.ReadExactly(scratch.AsSpan(0, take));
                    Emit(scratch.AsSpan(0, take));
                    remaining -= take;
                }
            }

            if (cursor.Remaining == 0) break;
            if (cursor.Remaining < 2)
                throw new InvalidDataException("Arknights LZ4 block ends inside a match offset.");
            var matchOffset = (cursor.ReadByte() << 8) | cursor.ReadByte();
            if (matchOffset == 0 || matchOffset > historyCount)
                throw new InvalidDataException($"Invalid Arknights LZ4 match offset {matchOffset}.");
            var matchLength = (token >> 4) & 0x0F;
            if (matchLength == 15)
            {
                int extra;
                do
                {
                    extra = cursor.ReadByte();
                    matchLength = checked(matchLength + extra);
                }
                while (extra == 0xFF);
            }
            matchLength = checked(matchLength + 4);

            var left = matchLength;
            while (left > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var take = Math.Min(scratch.Length, left);
                var sourceAt = (historyAt - matchOffset + Window) & (Window - 1);
                for (var i = 0; i < take; i++)
                {
                    // Update history while copying so overlapping matches repeat freshly written bytes.
                    var value = history[sourceAt];
                    scratch[i] = value;
                    history[historyAt] = value;
                    sourceAt = (sourceAt + 1) & (Window - 1);
                    historyAt = (historyAt + 1) & (Window - 1);
                    historyCount = Math.Min(Window, historyCount + 1);
                }

                // The match has already updated the history ring; only write and count the bytes.
                if (take > decodedLength - produced)
                    throw new InvalidDataException("Arknights LZ4 output exceeds its declared length.");
                output.Write(scratch.AsSpan(0, take));
                produced += take;
                left -= take;
            }
        }

        if (produced != decodedLength)
            throw new InvalidDataException(
                $"Arknights LZ4 wrote {produced} bytes, expected {decodedLength}.");
    }

    /// <summary>Standard overlapping LZ4 match copy; a source span may alias the destination tail.</summary>
    private static int CopyMatch(Span<byte> destination, int at, int offset, int length)
    {
        var start = at - offset;
        if (offset >= length)
        {
            destination.Slice(start, length).CopyTo(destination[at..]);
            return length;
        }

        var written = 0;
        while (written < length)
        {
            var run = Math.Min(offset, length - written);
            destination.Slice(start + written, run).CopyTo(destination.Slice(at + written, run));
            written += run;
        }

        return length;
    }

    private static int ReadExtendedLength(ReadOnlySpan<byte> source, ref int index)
    {
        var length = 0;
        byte value;
        do
        {
            if (index >= source.Length)
                throw new InvalidDataException("Truncated Arknights LZ4 extended length.");
            value = source[index++];
            length = checked(length + value);
        }
        while (value == 255);

        return length;
    }
}
