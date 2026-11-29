using AssetRipper.TextureDecoder.Astc;
using AssetRipper.TextureDecoder.Atc;
using AssetRipper.TextureDecoder.Bc;
using AssetRipper.TextureDecoder.Etc;
using AssetRipper.TextureDecoder.Pvrtc;
using AssetRipper.TextureDecoder.Rgb.Formats;
using AssetRipper.TextureDecoder.Yuy2;
using UnityAssetExplorer.Core.IO.Buffers;

namespace UnityAssetExplorer.Core.Assets.Texture2D;

/// <summary>
/// Managed ETC1/ETC2/EAC, ASTC, PVRTC, ATC and YUY2 decoding through AssetRipper.TextureDecoder.
/// Decoders produce top-down rows; Unity stores the logical image bottom-up, so the finished
/// RGBA32 image is flipped once, exactly like the BCn path. Formats without a real sample yet are
/// theoretical implementations and must be re-validated when one is available.
/// </summary>
public static class CompressedTextureDecoders
{
    public static bool IsSupported(TextureFormat format) => format switch
    {
        TextureFormat.DXT1 or TextureFormat.DXT5 or TextureFormat.BC4 or TextureFormat.BC5 or
        TextureFormat.BC7 or
        TextureFormat.PVRTC_RGB2 or TextureFormat.PVRTC_RGBA2 or
        TextureFormat.PVRTC_RGB4 or TextureFormat.PVRTC_RGBA4 or
        TextureFormat.ETC_RGB4 or TextureFormat.ETC_RGB4_3DS or
        TextureFormat.ETC2_RGB or TextureFormat.ETC2_RGBA1 or
        TextureFormat.ETC2_RGBA8 or TextureFormat.ETC_RGBA8_3DS or
        TextureFormat.EAC_R or TextureFormat.EAC_R_SIGNED or
        TextureFormat.EAC_RG or TextureFormat.EAC_RG_SIGNED or
        TextureFormat.ATC_RGB4 or TextureFormat.ATC_RGBA8 or
        TextureFormat.ASTC_4x4 or TextureFormat.ASTC_5x5 or TextureFormat.ASTC_6x6 or
        TextureFormat.ASTC_8x8 or TextureFormat.ASTC_10x10 or TextureFormat.ASTC_12x12 or
        TextureFormat.ASTC_RGBA_4x4 or TextureFormat.ASTC_RGBA_5x5 or TextureFormat.ASTC_RGBA_6x6 or
        TextureFormat.ASTC_RGBA_8x8 or TextureFormat.ASTC_RGBA_10x10 or TextureFormat.ASTC_RGBA_12x12 or
        TextureFormat.ASTC_HDR_4x4 or TextureFormat.ASTC_HDR_5x5 or TextureFormat.ASTC_HDR_6x6 or
        TextureFormat.ASTC_HDR_8x8 or TextureFormat.ASTC_HDR_10x10 or TextureFormat.ASTC_HDR_12x12 or
        TextureFormat.YUY2 => true,
        _ => false,
    };

    public static void Decode(TextureFormat format, ReadOnlySpan<byte> source, Span<byte> destination,
        int width, int height)
    {
        if (!IsSupported(format))
        {
            throw new NotSupportedException($"Texture format {format} has no managed compressed decoder.");
        }

        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        var required = TextureFormatInfo.GetMip0Size(format, width, height);
        if (required <= 0)
        {
            throw new NotSupportedException($"Texture format {format} has no known mip 0 size.");
        }

        if (source.Length < required)
        {
            throw new InvalidDataException(
                $"{format} mip {width}x{height} needs {required} bytes, source has {source.Length}.");
        }

        var pixelBytes = ArrayCapacity.Length(checked((long)width * height * 4));
        if (destination.Length < pixelBytes)
        {
            throw new ArgumentException(
                $"RGBA buffer needs {pixelBytes} bytes, destination has {destination.Length}.", nameof(destination));
        }

        ValidateFormatConstraints(format, width, height);
        var pixels = new byte[pixelBytes];
        try
        {
            DecodeToRgba32(format, source, pixels, width, height);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            throw new InvalidDataException($"{format} texture could not be decoded: {ex.Message}", ex);
        }

        FlipTopDown(pixels, destination, width, height);
    }

    /// <summary>BCn formats that already have a validated per-block preview path.</summary>
    public static bool IsBcnFormat(TextureFormat format) => format is
        TextureFormat.DXT1 or TextureFormat.DXT5 or TextureFormat.BC4 or
        TextureFormat.BC5 or TextureFormat.BC6H or TextureFormat.BC7;

    /// <summary>Standalone HDR-capable formats that can be preserved as Radiance .hdr.</summary>
    public static bool IsHdrExportFormat(TextureFormat format) => format is
        TextureFormat.RGBAHalf or TextureFormat.ASTC_HDR_4x4 or TextureFormat.ASTC_HDR_5x5 or
        TextureFormat.ASTC_HDR_6x6 or TextureFormat.ASTC_HDR_8x8 or
        TextureFormat.ASTC_HDR_10x10 or TextureFormat.ASTC_HDR_12x12;

    /// <summary>Decodes RGBAHalf/ASTC HDR to top-down linear RGBA floats for the Radiance writer.</summary>
    public static void DecodeHdr(TextureFormat format, ReadOnlySpan<byte> source, Span<float> destination,
        int width, int height)
    {
        if (!IsHdrExportFormat(format))
        {
            throw new NotSupportedException($"Texture format {format} is not an HDR export format.");
        }

        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        var required = TextureFormatInfo.GetMip0Size(format, width, height);
        if (required <= 0 || source.Length < required)
        {
            throw new InvalidDataException(
                $"{format} mip {width}x{height} needs {required} bytes, source has {source.Length}.");
        }

        var pixelCount = checked(width * height);
        if (destination.Length < checked((long)pixelCount * 4))
        {
            throw new ArgumentException("HDR RGBA buffer is too small.", nameof(destination));
        }

        var pixels = new ColorRGBA<Half>[ArrayCapacity.Length(pixelCount)];
        try
        {
            if (format == TextureFormat.RGBAHalf)
            {
                for (var i = 0; i < pixels.Length; i++)
                {
                    var offset = i * 8;
                    pixels[i] = new ColorRGBA<Half>(
                        BitConverter.UInt16BitsToHalf(System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(source[offset..])),
                        BitConverter.UInt16BitsToHalf(System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(source[(offset + 2)..])),
                        BitConverter.UInt16BitsToHalf(System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(source[(offset + 4)..])),
                        BitConverter.UInt16BitsToHalf(System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(source[(offset + 6)..])));
                }
            }
            else
            {
                var (blockWidth, blockHeight) = AstcBlockSize(format);
                AstcDecoder.DecodeASTC<ColorRGBA<Half>, Half>(source, width, height, blockWidth, blockHeight, pixels);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            throw new InvalidDataException($"{format} HDR texture could not be decoded: {ex.Message}", ex);
        }

        for (var y = 0; y < height; y++)
        {
            var sourceRow = (height - 1 - y) * width;
            var destinationRow = y * width * 4;
            for (var x = 0; x < width; x++)
            {
                var pixel = pixels[sourceRow + x];
                var index = destinationRow + x * 4;
                destination[index] = (float)pixel.R;
                destination[index + 1] = (float)pixel.G;
                destination[index + 2] = (float)pixel.B;
                destination[index + 3] = (float)pixel.A;
            }
        }
    }

    private static (int Width, int Height) AstcBlockSize(TextureFormat format) => format switch
    {
        TextureFormat.ASTC_HDR_4x4 => (4, 4),
        TextureFormat.ASTC_HDR_5x5 => (5, 5),
        TextureFormat.ASTC_HDR_6x6 => (6, 6),
        TextureFormat.ASTC_HDR_8x8 => (8, 8),
        TextureFormat.ASTC_HDR_10x10 => (10, 10),
        TextureFormat.ASTC_HDR_12x12 => (12, 12),
        _ => throw new ArgumentOutOfRangeException(nameof(format), format, "Not an ASTC HDR format."),
    };

    private static void DecodeToRgba32(TextureFormat format, ReadOnlySpan<byte> source, byte[] pixels,
        int width, int height)
    {
        switch (format)
        {
            case TextureFormat.DXT1:
                Bc1.Decompress<ColorRGBA<byte>, byte>(source, width, height, pixels);
                break;
            case TextureFormat.DXT5:
                Bc3.Decompress<ColorRGBA<byte>, byte>(source, width, height, pixels);
                break;
            case TextureFormat.BC4:
                Bc4.Decompress<ColorRGBA<byte>, byte>(source, width, height, pixels);
                break;
            case TextureFormat.BC5:
                Bc5.Decompress<ColorRGBA<byte>, byte>(source, width, height, pixels);
                break;
            case TextureFormat.BC7:
                Bc7.Decompress<ColorRGBA<byte>, byte>(source, width, height, pixels);
                break;
            case TextureFormat.PVRTC_RGB2:
            case TextureFormat.PVRTC_RGBA2:
                PvrtcDecoder.DecompressPVRTC<ColorRGBA<byte>, byte>(source, width, height, true, pixels);
                break;
            case TextureFormat.PVRTC_RGB4:
            case TextureFormat.PVRTC_RGBA4:
                PvrtcDecoder.DecompressPVRTC<ColorRGBA<byte>, byte>(source, width, height, false, pixels);
                break;
            case TextureFormat.ETC_RGB4:
            case TextureFormat.ETC_RGB4_3DS:
                EtcDecoder.DecompressETC<ColorRGBA<byte>, byte>(source, width, height, pixels);
                break;
            case TextureFormat.ETC2_RGB:
                EtcDecoder.DecompressETC2<ColorRGBA<byte>, byte>(source, width, height, pixels);
                break;
            case TextureFormat.ETC2_RGBA1:
                EtcDecoder.DecompressETC2A1<ColorRGBA<byte>, byte>(source, width, height, pixels);
                break;
            case TextureFormat.ETC2_RGBA8:
            case TextureFormat.ETC_RGBA8_3DS:
                EtcDecoder.DecompressETC2A8<ColorRGBA<byte>, byte>(source, width, height, pixels);
                break;
            case TextureFormat.EAC_R:
                EtcDecoder.DecompressEACRUnsigned<ColorRGBA<byte>, byte>(source, width, height, pixels);
                SetAlphaOpaque(pixels);
                break;
            case TextureFormat.EAC_R_SIGNED:
                EtcDecoder.DecompressEACRSigned<ColorRGBA<byte>, byte>(source, width, height, pixels);
                SetAlphaOpaque(pixels);
                break;
            case TextureFormat.EAC_RG:
                EtcDecoder.DecompressEACRGUnsigned<ColorRGBA<byte>, byte>(source, width, height, pixels);
                SetAlphaOpaque(pixels);
                break;
            case TextureFormat.EAC_RG_SIGNED:
                EtcDecoder.DecompressEACRGSigned<ColorRGBA<byte>, byte>(source, width, height, pixels);
                SetAlphaOpaque(pixels);
                break;
            case TextureFormat.ATC_RGB4:
                AtcDecoder.DecompressAtcRgb4<ColorRGBA<byte>, byte>(source, width, height, pixels);
                break;
            case TextureFormat.ATC_RGBA8:
                AtcDecoder.DecompressAtcRgba8<ColorRGBA<byte>, byte>(source, width, height, pixels);
                break;
            case TextureFormat.ASTC_4x4:
            case TextureFormat.ASTC_RGBA_4x4:
            case TextureFormat.ASTC_HDR_4x4:
                AstcDecoder.DecodeASTC<ColorRGBA<byte>, byte>(source, width, height, 4, 4, pixels);
                break;
            case TextureFormat.ASTC_5x5:
            case TextureFormat.ASTC_RGBA_5x5:
            case TextureFormat.ASTC_HDR_5x5:
                AstcDecoder.DecodeASTC<ColorRGBA<byte>, byte>(source, width, height, 5, 5, pixels);
                break;
            case TextureFormat.ASTC_6x6:
            case TextureFormat.ASTC_RGBA_6x6:
            case TextureFormat.ASTC_HDR_6x6:
                AstcDecoder.DecodeASTC<ColorRGBA<byte>, byte>(source, width, height, 6, 6, pixels);
                break;
            case TextureFormat.ASTC_8x8:
            case TextureFormat.ASTC_RGBA_8x8:
            case TextureFormat.ASTC_HDR_8x8:
                AstcDecoder.DecodeASTC<ColorRGBA<byte>, byte>(source, width, height, 8, 8, pixels);
                break;
            case TextureFormat.ASTC_10x10:
            case TextureFormat.ASTC_RGBA_10x10:
            case TextureFormat.ASTC_HDR_10x10:
                AstcDecoder.DecodeASTC<ColorRGBA<byte>, byte>(source, width, height, 10, 10, pixels);
                break;
            case TextureFormat.ASTC_12x12:
            case TextureFormat.ASTC_RGBA_12x12:
            case TextureFormat.ASTC_HDR_12x12:
                AstcDecoder.DecodeASTC<ColorRGBA<byte>, byte>(source, width, height, 12, 12, pixels);
                break;
            case TextureFormat.YUY2:
                Yuy2Decoder.DecompressYUY2<ColorRGBA<byte>, byte>(source, width, height, pixels);
                break;
            default:
                throw new NotSupportedException($"Texture format {format} has no managed compressed decoder.");
        }
    }

    private static void ValidateFormatConstraints(TextureFormat format, int width, int height)
    {
        switch (format)
        {
            case TextureFormat.PVRTC_RGB2:
            case TextureFormat.PVRTC_RGBA2:
            case TextureFormat.PVRTC_RGB4:
            case TextureFormat.PVRTC_RGBA4:
                // PVRTC requires a square power-of-two texture. Rejecting anything else is a format
                // constraint, not a size quota: the hardware format cannot represent it.
                if (width != height || !System.Numerics.BitOperations.IsPow2(width))
                {
                    throw new InvalidDataException(
                        $"PVRTC texture dimensions {width}x{height} are not square power-of-two.");
                }

                break;
            case TextureFormat.YUY2:
                if ((width & 1) != 0)
                {
                    throw new InvalidDataException($"YUY2 texture width {width} is not even.");
                }

                break;
        }
    }

    private static void SetAlphaOpaque(byte[] pixels)
    {
        for (var index = 3; index < pixels.Length; index += 4)
        {
            pixels[index] = 255;
        }
    }

    private static void FlipTopDown(ReadOnlySpan<byte> pixels, Span<byte> destination, int width, int height)
    {
        var rowBytes = checked(width * 4);
        for (var y = 0; y < height; y++)
        {
            var sourceRow = (height - 1 - y) * rowBytes;
            pixels.Slice(sourceRow, rowBytes).CopyTo(destination.Slice(y * rowBytes, rowBytes));
        }
    }
}
