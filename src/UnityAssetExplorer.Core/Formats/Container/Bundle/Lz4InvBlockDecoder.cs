namespace UnityAssetExplorer.Core.Formats.Container.Bundle;

/// <summary>
/// Private LZ4 variant used by VFS blocks in supported profiles: token nibbles are interleaved and the
/// match offset is big-endian. This is a game-private token layout that K4os cannot parse, so the token
/// walk stays here; the match copy follows the standard LZ4 overlap rule and uses span copies.
/// Same attribution as <see cref="Lz4BlockDecoder"/>.
/// </summary>
public static class Lz4InvBlockDecoder
{
    internal static int Decompress(ReadOnlySpan<byte> source, Span<byte> destination)
    {
        var sourceIndex = 0;
        var destinationIndex = 0;
        while (sourceIndex < source.Length)
        {
            var token = source[sourceIndex++];
            var literal = token & 0x33;
            var match = token & 0xCC;
            var literalLength = (literal & 3) | (literal >> 2);
            var matchLength = ((match >> 2) & 3) | (match >> 4);

            if (literalLength == 15)
                literalLength = checked(literalLength + ReadExtendedLength(source, ref sourceIndex));
            if (literalLength > source.Length - sourceIndex || literalLength > destination.Length - destinationIndex)
                throw new InvalidDataException("LZ4Inv literal run exceeds source or destination.");
            source.Slice(sourceIndex, literalLength).CopyTo(destination[destinationIndex..]);
            sourceIndex += literalLength;
            destinationIndex += literalLength;
            if (sourceIndex >= source.Length) break;

            if (source.Length - sourceIndex < 2)
                throw new InvalidDataException("Truncated LZ4Inv match offset.");
            var matchOffset = (source[sourceIndex] << 8) | source[sourceIndex + 1];
            sourceIndex += 2;
            if (matchOffset == 0 || matchOffset > destinationIndex)
                throw new InvalidDataException($"Invalid LZ4Inv match offset {matchOffset}.");

            if (matchLength == 15)
                matchLength = checked(matchLength + ReadExtendedLength(source, ref sourceIndex));
            matchLength = checked(matchLength + 4);
            if (matchLength > destination.Length - destinationIndex)
                throw new InvalidDataException("LZ4Inv match exceeds destination.");
            destinationIndex += CopyMatch(destination, destinationIndex, matchOffset, matchLength);
        }

        return destinationIndex;
    }

    /// <summary>Standard overlapping LZ4 match copy; a source span may alias the destination tail.</summary>
    private static int CopyMatch(Span<byte> destination, int at, int offset, int length)
    {
        var start = at - offset;
        // Non-overlapping: bulk copy. Overlapping: repeat 8-byte steps until the run is filled.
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
            if (index >= source.Length) throw new InvalidDataException("Truncated LZ4Inv extended length.");
            value = source[index++];
            length = checked(length + value);
        }
        while (value == 255);

        return length;
    }
}
