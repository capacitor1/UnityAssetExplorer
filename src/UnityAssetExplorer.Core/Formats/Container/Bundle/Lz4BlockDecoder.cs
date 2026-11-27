using K4os.Compression.LZ4;

namespace UnityAssetExplorer.Core.Formats.Container.Bundle;

/// <summary>
/// Decoder for the raw LZ4 block format (no frame header), as used by UnityFS blocks.
/// Delegates to K4os.Compression.LZ4 instead of a hand-written decoder.
/// </summary>
public static class Lz4BlockDecoder
{
    /// <summary>Decodes one raw LZ4 block and returns the number of bytes written.</summary>
    public static int Decompress(ReadOnlySpan<byte> source, Span<byte> destination)
    {
        var written = LZ4Codec.Decode(source, destination);
        if (written < 0)
        {
            throw new InvalidDataException("LZ4 block could not be decoded.");
        }

        return written;
    }

    /// <summary>
    /// Decodes one raw LZ4 block whose matches may reach into <paramref name="dictionary"/> before
    /// the block start. The dictionary is history only and is never written to the destination.
    /// </summary>
    public static int Decompress(ReadOnlySpan<byte> source, Span<byte> destination, ReadOnlySpan<byte> dictionary)
    {
        // K4os' dictionary overload takes a writable span even though it only reads history. Its
        // dictionary path also rejects a block when the history is empty, so a block without a
        // dictionary must use the plain overload; the two produce identical output otherwise.
        if (dictionary.IsEmpty)
            return Decompress(source, destination);
        var history = dictionary.ToArray();
        var written = LZ4Codec.Decode(source, history, destination);
        if (written < 0)
        {
            throw new InvalidDataException("LZ4 block could not be decoded.");
        }

        return written;
    }
}
