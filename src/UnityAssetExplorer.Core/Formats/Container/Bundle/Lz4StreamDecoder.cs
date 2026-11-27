using UnityAssetExplorer.Core.IO;
using UnityAssetExplorer.Core.IO.Buffers;

namespace UnityAssetExplorer.Core.Formats.Container.Bundle;

/// <summary>
/// Raw LZ4 blocks with a 64 KiB history window, for large disk-backed Shader segments.
/// Delegates the decode to K4os.Compression.LZ4 instead of a hand-written window loop.
/// </summary>
public static class Lz4StreamDecoder
{
    public static void Decompress(IRandomAccessSource source, Stream destination, long expectedLength,
        CancellationToken cancellationToken = default)
        => Decompress(source, destination, expectedLength, null, cancellationToken);

    /// <summary>
    /// Decompresses a raw LZ4 block whose matches may reference a preset dictionary. The
    /// dictionary contributes only match history and is never written to <paramref name="destination"/>.
    /// </summary>
    public static void Decompress(IRandomAccessSource source, Stream destination, long expectedLength,
        IRandomAccessSource? dictionary, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentOutOfRangeException.ThrowIfNegative(expectedLength);

        // The K4os block decoder needs the whole block in memory; oversized segments fall back to a
        // streaming decode so a block larger than a CLR array is never rejected.
        if (source.Length <= Array.MaxLength && expectedLength <= Array.MaxLength)
        {
            var compressed = new byte[(int)source.Length];
            source.ReadExactly(0, compressed);
            var output = new byte[(int)expectedLength];
            ReadOnlySpan<byte> dictionarySpan = [];
            if (dictionary is not null)
            {
                var dictLength = (int)Math.Min(dictionary.Length, 65536);
                var dict = new byte[dictLength];
                dictionary.ReadExactly(dictionary.Length - dictLength, dict);
                dictionarySpan = dict;
            }

            var written = Lz4BlockDecoder.Decompress(compressed, output, dictionarySpan);
            if (written != expectedLength)
            {
                throw new InvalidDataException($"LZ4 wrote {written} bytes, expected {expectedLength}.");
            }

            destination.Write(output, 0, written);
            return;
        }

        // A raw LZ4 block larger than one CLR array cannot be handed to K4os' span API. Walk the
        // block token stream through a 64 KiB history ring so oversized blocks stream normally.
        DecodeRawBlock(source, destination, expectedLength, dictionary, cancellationToken);
    }

    private static void DecodeRawBlock(IRandomAccessSource source, Stream destination, long expectedLength,
        IRandomAccessSource? dictionary, CancellationToken cancellationToken)
    {
        const int Window = 1 << 16;
        var history = new byte[Window];
        var historyCount = 0;
        var historyAt = 0;
        if (dictionary is not null)
        {
            var dictionaryLength = (int)Math.Min(dictionary.Length, Window);
            if (dictionaryLength > 0)
            {
                dictionary.ReadExactly(dictionary.Length - dictionaryLength,
                    history.AsSpan(0, dictionaryLength));
                historyCount = dictionaryLength;
                historyAt = dictionaryLength & (Window - 1);
            }
        }

        var cursor = new SourceCursor(source, 0, source.Length, bufferSize: 1 << 16,
            cancellationToken: cancellationToken);
        var scratch = new byte[Window];
        long produced = 0;

        void Emit(ReadOnlySpan<byte> bytes)
        {
            destination.Write(bytes);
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
            var literalLength = token >> 4;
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
                    throw new InvalidDataException("LZ4 literal run exceeds the block.");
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
                throw new InvalidDataException("LZ4 block ends inside a match offset.");
            var matchOffset = cursor.ReadUInt16();
            if (matchOffset == 0 || matchOffset > historyCount)
                throw new InvalidDataException($"Invalid LZ4 match offset {matchOffset}.");
            var matchLength = token & 0x0F;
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
                    // Update the history while copying so overlapping LZ4 matches repeat the
                    // bytes they have just produced, exactly like the reference overlap rule.
                    var value = history[sourceAt];
                    scratch[i] = value;
                    history[historyAt] = value;
                    sourceAt = (sourceAt + 1) & (Window - 1);
                    historyAt = (historyAt + 1) & (Window - 1);
                    historyCount = Math.Min(Window, historyCount + 1);
                }
                destination.Write(scratch.AsSpan(0, take));
                produced += take;
                left -= take;
            }
        }

        if (produced != expectedLength)
            throw new InvalidDataException($"LZ4 wrote {produced} bytes, expected {expectedLength}.");
    }
}
