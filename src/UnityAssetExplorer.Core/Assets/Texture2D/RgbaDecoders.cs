namespace UnityAssetExplorer.Core.Assets.Texture2D;

/// <summary>
/// Byte-order / channel-order conversion for uncompressed texture formats. All output is
/// top-down RGBA32; Unity stores rows bottom-up. BCn formats live in <see cref="BcDecoders"/>.
/// </summary>
public static class RgbaDecoders
{
    public static void FlipCopy(ReadOnlySpan<byte> source, Span<byte> destination, int width, int height, int bytesPerPixel)
    {
        var stride = width * bytesPerPixel;
        for (var y = 0; y < height; y++)
        {
            source.Slice((height - 1 - y) * stride, stride).CopyTo(destination[(y * stride)..]);
        }
    }

    public static void DecodeRgb24(ReadOnlySpan<byte> source, Span<byte> destination, int width, int height)
    {
        var sourceStride = width * 3;
        var destinationStride = width * 4;
        for (var y = 0; y < height; y++)
        {
            var sourceRow = (height - 1 - y) * sourceStride;
            var destinationRow = y * destinationStride;
            for (var x = 0; x < width; x++)
            {
                var s = sourceRow + x * 3;
                var d = destinationRow + x * 4;
                destination[d] = source[s];
                destination[d + 1] = source[s + 1];
                destination[d + 2] = source[s + 2];
                destination[d + 3] = 255;
            }
        }
    }

    public static void DecodeBgra32(ReadOnlySpan<byte> source, Span<byte> destination, int width, int height)
    {
        var stride = width * 4;
        for (var y = 0; y < height; y++)
        {
            var sourceRow = (height - 1 - y) * stride;
            var destinationRow = y * stride;
            for (var x = 0; x < width; x++)
            {
                var s = sourceRow + x * 4;
                var d = destinationRow + x * 4;
                destination[d] = source[s + 2];
                destination[d + 1] = source[s + 1];
                destination[d + 2] = source[s];
                destination[d + 3] = source[s + 3];
            }
        }
    }

    public static void DecodeArgb32(ReadOnlySpan<byte> source, Span<byte> destination, int width, int height)
    {
        var stride = width * 4;
        for (var y = 0; y < height; y++)
        {
            var sourceRow = (height - 1 - y) * stride;
            var destinationRow = y * stride;
            for (var x = 0; x < width; x++)
            {
                var s = sourceRow + x * 4;
                var d = destinationRow + x * 4;
                destination[d] = source[s + 1];
                destination[d + 1] = source[s + 2];
                destination[d + 2] = source[s + 3];
                destination[d + 3] = source[s];
            }
        }
    }

    public static void DecodeR8(ReadOnlySpan<byte> source, Span<byte> destination, int width, int height)
    {
        for (var y = 0; y < height; y++)
        {
            var sourceRow = (height - 1 - y) * width;
            var destinationRow = y * width * 4;
            for (var x = 0; x < width; x++)
            {
                var value = source[sourceRow + x];
                var d = destinationRow + x * 4;
                destination[d] = value;
                destination[d + 1] = value;
                destination[d + 2] = value;
                destination[d + 3] = 255;
            }
        }
    }
}
