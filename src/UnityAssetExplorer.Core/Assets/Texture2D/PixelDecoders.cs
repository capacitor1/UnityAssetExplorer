using System.Buffers.Binary;

namespace UnityAssetExplorer.Core.Assets.Texture2D;

/// <summary>
/// Uncompressed pixel format conversion to top-down RGBA32 for preview/PNG. Unity stores rows
/// bottom-up, so every decoder flips vertically.
/// </summary>
public static class PixelDecoders
{
    public static void Decode(TextureFormat format, ReadOnlySpan<byte> source, Span<byte> destination, int width, int height)
    {
        switch (format)
        {
            case TextureFormat.RGBA32:
                RgbaDecoders.FlipCopy(source, destination, width, height, 4);
                break;
            case TextureFormat.RGB24:
                RgbaDecoders.DecodeRgb24(source, destination, width, height);
                break;
            case TextureFormat.BGRA32:
                RgbaDecoders.DecodeBgra32(source, destination, width, height);
                break;
            case TextureFormat.ARGB32:
                RgbaDecoders.DecodeArgb32(source, destination, width, height);
                break;
            case TextureFormat.Alpha8:
            case TextureFormat.R8:
                RgbaDecoders.DecodeR8(source, destination, width, height);
                break;
            case TextureFormat.R8_SIGNED:
                DecodeSigned8(source, destination, width, height);
                break;
            case TextureFormat.RGB565:
                DecodeRgb565(source, destination, width, height);
                break;
            case TextureFormat.ARGB4444:
                DecodeArgb4444(source, destination, width, height);
                break;
            case TextureFormat.RGBA4444:
                DecodeRgba4444(source, destination, width, height);
                break;
            case TextureFormat.R16:
            case TextureFormat.R16_SIGNED:
                DecodeR16(source, destination, width, height, format == TextureFormat.R16_SIGNED);
                break;
            case TextureFormat.RG16:
            case TextureFormat.RG16_SIGNED:
                DecodeRg16(source, destination, width, height, format == TextureFormat.RG16_SIGNED);
                break;
            case TextureFormat.RG32:
                DecodeRg32(source, destination, width, height);
                break;
            case TextureFormat.RGB48:
            case TextureFormat.RGBA64:
                DecodeWide(source, destination, width, height, format == TextureFormat.RGBA64 ? 4 : 3);
                break;
            case TextureFormat.RHalf:
                DecodeHalf(source, destination, width, height, 1);
                break;
            case TextureFormat.RGHalf:
                DecodeHalf(source, destination, width, height, 2);
                break;
            case TextureFormat.RGBAHalf:
                DecodeHalf(source, destination, width, height, 4);
                break;
            case TextureFormat.RFloat:
                DecodeFloat(source, destination, width, height, 1);
                break;
            case TextureFormat.RGFloat:
                DecodeFloat(source, destination, width, height, 2);
                break;
            case TextureFormat.RGBAFloat:
                DecodeFloat(source, destination, width, height, 4);
                break;
            case TextureFormat.RGB9e5Float:
                DecodeRgb9e5(source, destination, width, height);
                break;
            default:
                throw new NotSupportedException($"Texture format {format} has no uncompressed decoder.");
        }
    }

    private static void DecodeSigned8(ReadOnlySpan<byte> source, Span<byte> destination, int width, int height)
    {
        for (var y = 0; y < height; y++)
        {
            var sourceRow = (height - 1 - y) * width;
            var destinationRow = y * width * 4;
            for (var x = 0; x < width; x++)
            {
                var value = (byte)(source[sourceRow + x] + 128);
                var index = destinationRow + x * 4;
                destination[index] = value;
                destination[index + 1] = value;
                destination[index + 2] = value;
                destination[index + 3] = 255;
            }
        }
    }

    private static void DecodeRgb565(ReadOnlySpan<byte> source, Span<byte> destination, int width, int height)
    {
        for (var y = 0; y < height; y++)
        {
            var sourceRow = (height - 1 - y) * width * 2;
            var destinationRow = y * width * 4;
            for (var x = 0; x < width; x++)
            {
                var value = BinaryPrimitives.ReadUInt16LittleEndian(source[(sourceRow + x * 2)..]);
                var r = (value >> 11) & 0x1F;
                var g = (value >> 5) & 0x3F;
                var b = value & 0x1F;
                var index = destinationRow + x * 4;
                destination[index] = (byte)((r << 3) | (r >> 2));
                destination[index + 1] = (byte)((g << 2) | (g >> 4));
                destination[index + 2] = (byte)((b << 3) | (b >> 2));
                destination[index + 3] = 255;
            }
        }
    }

    private static void DecodeArgb4444(ReadOnlySpan<byte> source, Span<byte> destination, int width, int height)
    {
        for (var y = 0; y < height; y++)
        {
            var sourceRow = (height - 1 - y) * width * 2;
            var destinationRow = y * width * 4;
            for (var x = 0; x < width; x++)
            {
                var value = BinaryPrimitives.ReadUInt16LittleEndian(source[(sourceRow + x * 2)..]);
                var index = destinationRow + x * 4;
                destination[index] = Expand4((value >> 8) & 0xF);
                destination[index + 1] = Expand4((value >> 4) & 0xF);
                destination[index + 2] = Expand4(value & 0xF);
                destination[index + 3] = Expand4((value >> 12) & 0xF);
            }
        }
    }

    private static void DecodeRgba4444(ReadOnlySpan<byte> source, Span<byte> destination, int width, int height)
    {
        for (var y = 0; y < height; y++)
        {
            var sourceRow = (height - 1 - y) * width * 2;
            var destinationRow = y * width * 4;
            for (var x = 0; x < width; x++)
            {
                var value = BinaryPrimitives.ReadUInt16LittleEndian(source[(sourceRow + x * 2)..]);
                var index = destinationRow + x * 4;
                destination[index] = Expand4((value >> 12) & 0xF);
                destination[index + 1] = Expand4((value >> 8) & 0xF);
                destination[index + 2] = Expand4((value >> 4) & 0xF);
                destination[index + 3] = Expand4(value & 0xF);
            }
        }
    }

    private static void DecodeR16(ReadOnlySpan<byte> source, Span<byte> destination, int width, int height, bool signed)
    {
        for (var y = 0; y < height; y++)
        {
            var sourceRow = (height - 1 - y) * width * 2;
            var destinationRow = y * width * 4;
            for (var x = 0; x < width; x++)
            {
                var raw = BinaryPrimitives.ReadUInt16LittleEndian(source[(sourceRow + x * 2)..]);
                var value = signed ? (byte)((short)raw >> 8) : (byte)(raw >> 8);
                var index = destinationRow + x * 4;
                destination[index] = value;
                destination[index + 1] = value;
                destination[index + 2] = value;
                destination[index + 3] = 255;
            }
        }
    }

    private static void DecodeRg16(ReadOnlySpan<byte> source, Span<byte> destination, int width, int height, bool signed)
    {
        for (var y = 0; y < height; y++)
        {
            var sourceRow = (height - 1 - y) * width * 2;
            var destinationRow = y * width * 4;
            for (var x = 0; x < width; x++)
            {
                var r = source[sourceRow + x * 2];
                var g = source[sourceRow + x * 2 + 1];
                if (signed)
                {
                    r = (byte)(r + 128);
                    g = (byte)(g + 128);
                }

                var index = destinationRow + x * 4;
                destination[index] = r;
                destination[index + 1] = g;
                destination[index + 2] = 0;
                destination[index + 3] = 255;
            }
        }
    }

    private static void DecodeRg32(ReadOnlySpan<byte> source, Span<byte> destination, int width, int height)
    {
        for (var y = 0; y < height; y++)
        {
            var sourceRow = (height - 1 - y) * width * 4;
            var destinationRow = y * width * 4;
            for (var x = 0; x < width; x++)
            {
                var r = BinaryPrimitives.ReadUInt16LittleEndian(source[(sourceRow + x * 4)..]);
                var g = BinaryPrimitives.ReadUInt16LittleEndian(source[(sourceRow + x * 4 + 2)..]);
                var index = destinationRow + x * 4;
                destination[index] = (byte)(r >> 8);
                destination[index + 1] = (byte)(g >> 8);
                destination[index + 2] = 0;
                destination[index + 3] = 255;
            }
        }
    }

    private static void DecodeWide(ReadOnlySpan<byte> source, Span<byte> destination, int width, int height, int channels)
    {
        var bytesPerPixel = channels * 2;
        for (var y = 0; y < height; y++)
        {
            var sourceRow = (height - 1 - y) * width * bytesPerPixel;
            var destinationRow = y * width * 4;
            for (var x = 0; x < width; x++)
            {
                var sourceIndex = sourceRow + x * bytesPerPixel;
                var index = destinationRow + x * 4;
                destination[index] = (byte)(BinaryPrimitives.ReadUInt16LittleEndian(source[sourceIndex..]) >> 8);
                destination[index + 1] = channels >= 2
                    ? (byte)(BinaryPrimitives.ReadUInt16LittleEndian(source[(sourceIndex + 2)..]) >> 8)
                    : destination[index];
                destination[index + 2] = channels >= 3
                    ? (byte)(BinaryPrimitives.ReadUInt16LittleEndian(source[(sourceIndex + 4)..]) >> 8)
                    : destination[index];
                destination[index + 3] = channels >= 4
                    ? (byte)(BinaryPrimitives.ReadUInt16LittleEndian(source[(sourceIndex + 6)..]) >> 8)
                    : (byte)255;
            }
        }
    }

    private static void DecodeHalf(ReadOnlySpan<byte> source, Span<byte> destination, int width, int height, int channels)
    {
        var bytesPerPixel = channels * 2;
        for (var y = 0; y < height; y++)
        {
            var sourceRow = (height - 1 - y) * width * bytesPerPixel;
            var destinationRow = y * width * 4;
            for (var x = 0; x < width; x++)
            {
                var sourceIndex = sourceRow + x * bytesPerPixel;
                var index = destinationRow + x * 4;
                var r = BitConverter.UInt16BitsToHalf(BinaryPrimitives.ReadUInt16LittleEndian(source[sourceIndex..]));
                destination[index] = ToByte((float)r);
                destination[index + 1] = channels >= 2
                    ? ToByte((float)BitConverter.UInt16BitsToHalf(BinaryPrimitives.ReadUInt16LittleEndian(source[(sourceIndex + 2)..])))
                    : destination[index];
                destination[index + 2] = channels >= 3
                    ? ToByte((float)BitConverter.UInt16BitsToHalf(BinaryPrimitives.ReadUInt16LittleEndian(source[(sourceIndex + 4)..])))
                    : destination[index];
                destination[index + 3] = channels >= 4
                    ? ToByte((float)BitConverter.UInt16BitsToHalf(BinaryPrimitives.ReadUInt16LittleEndian(source[(sourceIndex + 6)..])))
                    : (byte)255;
            }
        }
    }

    private static void DecodeFloat(ReadOnlySpan<byte> source, Span<byte> destination, int width, int height, int channels)
    {
        var bytesPerPixel = channels * 4;
        for (var y = 0; y < height; y++)
        {
            var sourceRow = (height - 1 - y) * width * bytesPerPixel;
            var destinationRow = y * width * 4;
            for (var x = 0; x < width; x++)
            {
                var sourceIndex = sourceRow + x * bytesPerPixel;
                var index = destinationRow + x * 4;
                var r = BinaryPrimitives.ReadSingleLittleEndian(source[sourceIndex..]);
                destination[index] = ToByte((float)r);
                destination[index + 1] = channels >= 2
                    ? ToByte(BinaryPrimitives.ReadSingleLittleEndian(source[(sourceIndex + 4)..]))
                    : destination[index];
                destination[index + 2] = channels >= 3
                    ? ToByte(BinaryPrimitives.ReadSingleLittleEndian(source[(sourceIndex + 8)..]))
                    : destination[index];
                destination[index + 3] = channels >= 4
                    ? ToByte(BinaryPrimitives.ReadSingleLittleEndian(source[(sourceIndex + 12)..]))
                    : (byte)255;
            }
        }
    }

    private static void DecodeRgb9e5(ReadOnlySpan<byte> source, Span<byte> destination, int width, int height)
    {
        for (var y = 0; y < height; y++)
        {
            var sourceRow = (height - 1 - y) * width * 4;
            var destinationRow = y * width * 4;
            for (var x = 0; x < width; x++)
            {
                var value = BinaryPrimitives.ReadUInt32LittleEndian(source[(sourceRow + x * 4)..]);
                var exponent = (int)((value >> 27) & 0x1F) - 15;
                var scale = MathF.Pow(2f, exponent) / (1 << 9);
                var index = destinationRow + x * 4;
                destination[index] = ToByte(((value >> 18) & 0x1FF) * scale);
                destination[index + 1] = ToByte(((value >> 9) & 0x1FF) * scale);
                destination[index + 2] = ToByte((value & 0x1FF) * scale);
                destination[index + 3] = 255;
            }
        }
    }

    private static byte Expand4(int value) => (byte)((value << 4) | value);

    private static byte ToByte(float value)
        => float.IsFinite(value) ? (byte)Math.Clamp(value * 255f, 0f, 255f) : (byte)0;
}
