using BCnEncoder.Decoder;
using BCnEncoder.Shared;

namespace UnityAssetExplorer.Core.Assets.Texture2D;

/// <summary>
/// Managed BCn (BC1–BC7) decoding via BCnEncoder.Net. Unity's decoded pixel rows are bottom-up;
/// this helper flips the entire logical image, including rows within each block, to top-down RGBA32.
/// </summary>
public static class BcDecoders
{
    /// <summary>Decodes one logical mip to top-down RGBA32; validates its actual input/output ranges first.</summary>
    public static void Decode(
        ReadOnlySpan<byte> source,
        Span<byte> destination,
        int width,
        int height,
        CompressionFormat format)
    {
        var decoder = new BcDecoder();
        var sourceLength = ValidateBuffers(source, destination, width, height, format, decoder);
        // DecodeRaw needs a byte[]; copy only the exact mip prefix (padding beyond it is not input).
        var input = source[..sourceLength].ToArray();
        var pixels = decoder.DecodeRaw(input, width, height, format);
        CopyTopDown(pixels, destination, width, height);
    }

    /// <summary>
    /// Array overload for callers that already materialized the mip, so the block data is not
    /// copied a second time before decoding.
    /// </summary>
    public static void Decode(
        byte[] source,
        Span<byte> destination,
        int width,
        int height,
        CompressionFormat format)
    {
        ArgumentNullException.ThrowIfNull(source);
        var decoder = new BcDecoder();
        var sourceLength = ValidateBuffers(source, destination, width, height, format, decoder);
        var pixels = decoder.DecodeRaw(sourceLength == source.Length ? source : source.AsSpan(0, sourceLength).ToArray(),
            width, height, format);
        CopyTopDown(pixels, destination, width, height);
    }

    public static void DecodeBc1(ReadOnlySpan<byte> source, Span<byte> destination, int width, int height)
        => Decode(source, destination, width, height, CompressionFormat.Bc1WithAlpha);

    public static void DecodeBc3(ReadOnlySpan<byte> source, Span<byte> destination, int width, int height)
        => Decode(source, destination, width, height, CompressionFormat.Bc3);

    public static void DecodeBc4(ReadOnlySpan<byte> source, Span<byte> destination, int width, int height)
        => Decode(source, destination, width, height, CompressionFormat.Bc4);

    public static void DecodeBc5(ReadOnlySpan<byte> source, Span<byte> destination, int width, int height)
        => Decode(source, destination, width, height, CompressionFormat.Bc5);

    public static void DecodeBc7(ReadOnlySpan<byte> source, Span<byte> destination, int width, int height)
        => Decode(source, destination, width, height, CompressionFormat.Bc7);

    /// <summary>BC6H is HDR; the preview tonemaps to 8-bit sRGB.</summary>
    public static void DecodeBc6h(ReadOnlySpan<byte> source, Span<byte> destination, int width, int height)
    {
        var decoder = new BcDecoder();
        var sourceLength = ValidateBuffers(source, destination, width, height, CompressionFormat.Bc6U, decoder);
        DecodeHdrBlocks(decoder, source[..sourceLength].ToArray(), destination, width, height);
    }

    /// <summary>Array overload that reuses an already materialized mip instead of copying it again.</summary>
    public static void DecodeBc6h(byte[] source, Span<byte> destination, int width, int height)
    {
        ArgumentNullException.ThrowIfNull(source);
        var decoder = new BcDecoder();
        var sourceLength = ValidateBuffers(source, destination, width, height, CompressionFormat.Bc6U, decoder);
        DecodeHdrBlocks(decoder, sourceLength == source.Length ? source : source.AsSpan(0, sourceLength).ToArray(),
            destination, width, height);
    }

    private static void DecodeHdrBlocks(BcDecoder decoder, byte[] blocks, Span<byte> destination, int width, int height)
    {
        var pixels = decoder.DecodeRawHdr(blocks, width, height, CompressionFormat.Bc6U);

        for (var y = 0; y < height; y++)
        {
            var sourceRow = (height - 1 - y) * width;
            var destinationRow = y * width * 4;
            for (var x = 0; x < width; x++)
            {
                var pixel = pixels[sourceRow + x];
                var index = destinationRow + x * 4;
                destination[index] = Tonemap(pixel.r);
                destination[index + 1] = Tonemap(pixel.g);
                destination[index + 2] = Tonemap(pixel.b);
                destination[index + 3] = 255;
            }
        }
    }

    private static void CopyTopDown(ColorRgba32[] pixels, Span<byte> destination, int width, int height)
    {
        // Match Texture2DExtensions.ConvertToImage(true) -> ImageExtensions.FlipVertical:
        // decode/crop to width x height first, then reverse complete pixel rows, not block rows.
        for (var y = 0; y < height; y++)
        {
            var sourceRow = (height - 1 - y) * width;
            var destinationRow = y * width * 4;
            for (var x = 0; x < width; x++)
            {
                var pixel = pixels[sourceRow + x];
                var index = destinationRow + x * 4;
                destination[index] = pixel.r;
                destination[index + 1] = pixel.g;
                destination[index + 2] = pixel.b;
                destination[index + 3] = pixel.a;
            }
        }
    }

    private static int ValidateBuffers(ReadOnlySpan<byte> source, Span<byte> destination,
        int width, int height, CompressionFormat format, BcDecoder decoder)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        var blockSize = decoder.GetBlockSize(format);
        if (blockSize <= 0)
            throw new NotSupportedException($"Compression format {format} is not a block format.");
        var sourceLength = checked(((width + 3L) / 4) * ((height + 3L) / 4) * blockSize);
        if (sourceLength > source.Length)
            throw new InvalidDataException($"{format} mip {width}x{height} needs {sourceLength} bytes, source has {source.Length}.");
        var destinationLength = checked((long)width * height * 4);
        if (destinationLength > destination.Length)
            throw new ArgumentException($"RGBA buffer needs {destinationLength} bytes, destination has {destination.Length}.", nameof(destination));
        return (int)sourceLength;
    }

    private static byte Tonemap(float value)
    {
        if (!float.IsFinite(value) || value <= 0)
        {
            return 0;
        }

        // Reinhard + sRGB-ish gamma so the preview is viewable in a normal PNG viewer.
        var mapped = value / (1 + value);
        var gamma = MathF.Pow(mapped, 1f / 2.2f);
        return (byte)Math.Clamp(gamma * 255f, 0f, 255f);
    }
}
