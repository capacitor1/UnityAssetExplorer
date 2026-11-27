using SevenZip.Compression.LZMA;
using UnityAssetExplorer.Core.IO;

namespace UnityAssetExplorer.Core.Formats.Container.Bundle;

/// <summary>
/// Unity LZMA block decoder. Each block starts with the 5-byte LZMA properties header and has
/// no 8-byte size prefix; the uncompressed size comes from the block table.
/// </summary>
/// <remarks>
/// Verified against <c>samples/unity6000/ev018_moc.asset</c> data blocks (68 MB block).
/// The 7-Zip port consumes <see cref="Stream"/>, so decoding writes straight to the caller's
/// stream and never materializes the uncompressed block.
/// </remarks>
public static class LzmaBlockDecoder
{
    private const int PropertiesSize = 5;

    /// <summary>Decodes a block into a caller-provided buffer.</summary>
    public static int Decompress(ReadOnlySpan<byte> source, Span<byte> destination)
    {
        var compressed = source.ToArray();
        using var output = new MemoryStream(destination.Length);
        Decompress(compressed, compressed.Length, destination.Length, output);
        output.Position = 0;
        output.ReadExactly(destination);
        return destination.Length;
    }

    /// <summary>Decodes a block straight into <paramref name="destination"/>.</summary>
    /// <param name="source">Block bytes, including the 5-byte properties header. The buffer is
    /// not modified and is only read during this call.</param>
    /// <param name="length">Number of valid bytes in <paramref name="source"/>.</param>
    /// <param name="uncompressedSize">Expected output size from the block table.</param>
    /// <param name="destination">Destination stream; exactly <paramref name="uncompressedSize"/>
    /// bytes are written.</param>
    public static void Decompress(byte[] source, int length, long uncompressedSize, Stream destination)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(destination);

        if (length <= PropertiesSize)
        {
            throw new InvalidDataException("LZMA block is too short to contain a properties header.");
        }

        if (uncompressedSize < 0)
        {
            throw new InvalidDataException($"LZMA block declares a negative size {uncompressedSize}.");
        }

        var properties = source.AsSpan(0, PropertiesSize).ToArray();
        var decoder = new Decoder();
        decoder.SetDecoderProperties(properties);

        using var input = new MemoryStream(source, PropertiesSize, length - PropertiesSize, writable: false);
        decoder.Code(input, destination, length - PropertiesSize, uncompressedSize, null);
    }

    /// <summary>Streams a source slice of any representable size without a compressed-block array.</summary>
    public static void Decompress(IRandomAccessSource source, long uncompressedSize, Stream destination,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentOutOfRangeException.ThrowIfNegative(uncompressedSize);
        if (source.Length <= PropertiesSize)
        {
            throw new InvalidDataException("LZMA block is too short to contain a properties header.");
        }

        var properties = new byte[PropertiesSize];
        source.ReadExactly(0, properties);
        var decoder = new Decoder();
        decoder.SetDecoderProperties(properties);
        using var input = new BufferedStream(
            new SourceReadStream(source.Slice(PropertiesSize, source.Length - PropertiesSize), cancellationToken),
            64 << 10);
        using var output = new ExpectedLengthWriteStream(destination, uncompressedSize, cancellationToken);
        decoder.Code(input, output, source.Length - PropertiesSize, uncompressedSize, null);
        output.VerifyComplete();
    }
}
