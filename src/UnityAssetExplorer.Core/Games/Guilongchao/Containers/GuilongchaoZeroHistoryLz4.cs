namespace UnityAssetExplorer.Core.Games.Guilongchao.Containers;

/// <summary>
/// LZ4 block decoder for GuiLongChao blocks-info. The bundle writer compresses blocks-info as the
/// first block of a stream whose 64 KiB match window starts as zeros, so the leading distances may
/// point before the start of the stream; those bytes are zero, not corruption. Data blocks instead
/// continue that same window with the previous blocks' decoded bytes and use the shared K4os path.
/// </summary>
internal static class GuilongchaoZeroHistoryLz4
{
    private const int WindowSize = 65536;

    /// <summary>Decodes one raw LZ4 block whose unwritten history reads as zeros.</summary>
    public static void Decompress(ReadOnlySpan<byte> source, Span<byte> destination)
    {
        var input = 0;
        var output = 0;
        while (true)
        {
            if (input >= source.Length)
            {
                throw new InvalidDataException("GuiLongChao blocks-info LZ4 stream ends without a token.");
            }

            var token = source[input++];
            var literal = token >> 4;
            if (literal == 0xF)
            {
                int extra;
                do
                {
                    if (input >= source.Length)
                    {
                        throw new InvalidDataException("GuiLongChao blocks-info LZ4 literal length is truncated.");
                    }

                    extra = source[input++];
                    literal = checked(literal + extra);
                }
                while (extra == 0xFF);
            }

            if (literal > destination.Length - output || literal > source.Length - input)
            {
                throw new InvalidDataException("GuiLongChao blocks-info LZ4 literal run exceeds its block.");
            }

            source.Slice(input, literal).CopyTo(destination.Slice(output));
            input += literal;
            output += literal;
            if (input >= source.Length)
            {
                break;
            }

            if (source.Length - input < 2)
            {
                throw new InvalidDataException("GuiLongChao blocks-info LZ4 stream ends inside a match offset.");
            }

            var distance = source[input] | (source[input + 1] << 8);
            input += 2;
            var match = token & 0xF;
            if (match == 0xF)
            {
                int extra;
                do
                {
                    if (input >= source.Length)
                    {
                        throw new InvalidDataException("GuiLongChao blocks-info LZ4 match length is truncated.");
                    }

                    extra = source[input++];
                    match = checked(match + extra);
                }
                while (extra == 0xFF);
            }

            match += 4;
            if (distance == 0 || distance > WindowSize)
            {
                throw new InvalidDataException(
                    $"GuiLongChao blocks-info LZ4 match distance {distance} is outside the 64 KiB window.");
            }

            if (match > destination.Length - output)
            {
                throw new InvalidDataException("GuiLongChao blocks-info LZ4 match exceeds the declared size.");
            }

            // Bytes before the stream start are zeros. Fill only that prefix from the zero window,
            // then continue with normal overlapping copies for the rest of the match.
            var fromWindow = distance - output;
            if (fromWindow > 0)
            {
                var zeros = Math.Min(match, fromWindow);
                destination.Slice(output, zeros).Clear();
                output += zeros;
                match -= zeros;
            }

            while (match-- > 0)
            {
                destination[output] = destination[output - distance];
                output++;
            }
        }

        if (output != destination.Length)
        {
            throw new InvalidDataException(
                $"GuiLongChao blocks-info LZ4 wrote {output} bytes, expected {destination.Length}.");
        }
    }
}
