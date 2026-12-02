using System.Buffers.Binary;

namespace UnityAssetExplorer.Core.Assets.Texture3D;

/// <summary>
/// Minimal DDS writer for volume textures. Formats with a DXGI equivalent use a DX10 header and
/// the standard 3D resource dimension; 24-bit and packed 16-bit formats use the legacy mask header
/// so the bytes stay exact. Rows are flipped from Unity's bottom-up order to DDS' top-down order.
/// </summary>
internal static class DdsWriter
{
    private const uint DdsMagic = 0x20534444; // "DDS "
    private const int HeaderSize = 124;
    private const int PixelFormatOffset = 76;
    private const int Dx10Size = 20;

    private const uint DdsdCaps = 0x1;
    private const uint DdsdHeight = 0x2;
    private const uint DdsdWidth = 0x4;
    private const uint DdsdPitch = 0x8;
    private const uint DdsdPixelFormat = 0x1000;
    private const uint DdsdMipMapCount = 0x20000;
    private const uint DdsdDepth = 0x800000;

    private const uint DdpfAlphaPixels = 0x1;
    private const uint DdpfRgb = 0x40;
    private const uint DdpfFourCc = 0x4;

    private const uint DdscapsComplex = 0x8;
    private const uint DdscapsTexture = 0x1000;
    private const uint DdscapsMipMap = 0x400000;
    private const uint Ddscaps2Volume = 0x200000;

    public static void Write(Texture3DView view, Stream output, CancellationToken cancellationToken)
    {
        var format = view.ExportFormat;
        var decodedVolume = view.Format.IsBlockCompressed;
        var mipCount = view.EffectiveMipCount;
        var width = view.MipWidth(0);
        var height = view.MipHeight(0);
        var depth = view.MipDepth(0);
        var sourceBpp = format.BytesPerPixel;
        var outputBpp = format.PadToFourChannels ? checked(sourceBpp / 3 * 4) : sourceBpp;
        var reorderArgb = format.Packed == Texture3DPackedKind.Argb32;

        var headerLength = format.DxgiFormat >= 0 ? HeaderSize + 4 + Dx10Size : HeaderSize + 4;
        var header = new byte[headerLength];
        BinaryPrimitives.WriteUInt32LittleEndian(header, DdsMagic);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(4), HeaderSize);
        var flags = DdsdCaps | DdsdHeight | DdsdWidth | DdsdPitch | DdsdPixelFormat | DdsdMipMapCount | DdsdDepth;
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(8), flags);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(12), height);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(16), width);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(20), checked(width * outputBpp));
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(24), depth);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(28), mipCount);

        var pixelFormat = header.AsSpan(PixelFormatOffset, 32);
        BinaryPrimitives.WriteInt32LittleEndian(pixelFormat, 32);
        if (format.DxgiFormat >= 0)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(pixelFormat[4..], DdpfFourCc);
            "DX10"u8.CopyTo(pixelFormat[8..]);
        }
        else
        {
            var legacy = format.Legacy
                ?? throw new NotSupportedException(
                    $"Texture3D format {format.Name} has neither a DXGI format nor legacy DDS masks.");
            BinaryPrimitives.WriteUInt32LittleEndian(pixelFormat[4..],
                DdpfRgb | (legacy.AMask != 0 ? DdpfAlphaPixels : 0));
            BinaryPrimitives.WriteUInt32LittleEndian(pixelFormat[12..], legacy.BitCount);
            BinaryPrimitives.WriteUInt32LittleEndian(pixelFormat[16..], legacy.RMask);
            BinaryPrimitives.WriteUInt32LittleEndian(pixelFormat[20..], legacy.GMask);
            BinaryPrimitives.WriteUInt32LittleEndian(pixelFormat[24..], legacy.BMask);
            BinaryPrimitives.WriteUInt32LittleEndian(pixelFormat[28..], legacy.AMask);
        }

        var caps = DdscapsTexture | DdscapsComplex | (mipCount > 1 ? DdscapsMipMap : 0);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(108), caps);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(112), Ddscaps2Volume);

        if (format.DxgiFormat >= 0)
        {
            var dx10 = header.AsSpan(HeaderSize + 4, Dx10Size);
            BinaryPrimitives.WriteUInt32LittleEndian(dx10, (uint)format.DxgiFormat);
            BinaryPrimitives.WriteUInt32LittleEndian(dx10[4..], 4); // D3D10_RESOURCE_DIMENSION_TEXTURE3D
            BinaryPrimitives.WriteUInt32LittleEndian(dx10[8..], 0); // miscFlag
            BinaryPrimitives.WriteUInt32LittleEndian(dx10[12..], 1); // arraySize (3D uses depth)
            BinaryPrimitives.WriteUInt32LittleEndian(dx10[16..], 0); // miscFlags2
        }

        output.Write(header);
        if (decodedVolume)
        {
            // Block-compressed volumes are decoded once per slice; the decoder already flips the
            // serialized bottom-up payload into top-down rows.
            for (var level = 0; level < mipCount; level++)
            {
                var levelWidth = view.MipWidth(level);
                var levelHeight = view.MipHeight(level);
                var levelDepth = view.MipDepth(level);
                var slice = new byte[checked(levelWidth * levelHeight * 4)];
                for (var index = 0; index < levelDepth; index++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    view.ReadDecodedSlice(level, index, slice, cancellationToken);
                    output.Write(slice);
                }
            }

            return;
        }

        var sourceRowBytes = checked(width * sourceBpp);
        var outputRowBytes = checked(width * outputBpp);
        var sourceBuffer = new byte[sourceRowBytes];
        var outputBuffer = format.PadToFourChannels || reorderArgb ? new byte[outputRowBytes] : null;
        var channelBytes = format.PadToFourChannels ? sourceBpp / 3 : 0;

        for (var level = 0; level < mipCount; level++)
        {
            var levelWidth = view.MipWidth(level);
            var levelHeight = view.MipHeight(level);
            var levelDepth = view.MipDepth(level);
            sourceRowBytes = checked(levelWidth * sourceBpp);
            outputRowBytes = checked(levelWidth * outputBpp);
            for (var slice = 0; slice < levelDepth; slice++)
            {
                for (var row = 0; row < levelHeight; row++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    view.ReadTopDownRow(level, slice, row, sourceBuffer.AsSpan(0, sourceRowBytes), cancellationToken);
                    if (format.PadToFourChannels)
                    {
                        ExpandRows(sourceBuffer.AsSpan(0, sourceRowBytes), outputBuffer!.AsSpan(0, outputRowBytes),
                            levelWidth, sourceBpp, channelBytes, format.PadValue);
                        output.Write(outputBuffer!, 0, outputRowBytes);
                    }
                    else if (reorderArgb)
                    {
                        ReorderArgbRows(sourceBuffer.AsSpan(0, sourceRowBytes), outputBuffer!.AsSpan(0, outputRowBytes),
                            levelWidth);
                        output.Write(outputBuffer!, 0, outputRowBytes);
                    }
                    else
                    {
                        output.Write(sourceBuffer, 0, sourceRowBytes);
                    }
                }
            }
        }
    }

    private static void ReorderArgbRows(ReadOnlySpan<byte> source, Span<byte> destination, int width)
    {
        for (var x = 0; x < width; x++)
        {
            var s = x * 4;
            var d = x * 4;
            destination[d] = source[s + 1];
            destination[d + 1] = source[s + 2];
            destination[d + 2] = source[s + 3];
            destination[d + 3] = source[s];
        }
    }

    private static void ExpandRows(ReadOnlySpan<byte> source, Span<byte> destination, int width,
        int sourceBytesPerPixel, int channelBytes, uint padValue)
    {
        for (var x = 0; x < width; x++)
        {
            var sourcePixel = source.Slice(x * sourceBytesPerPixel, sourceBytesPerPixel);
            var destinationPixel = destination.Slice(x * (sourceBytesPerPixel + channelBytes),
                sourceBytesPerPixel + channelBytes);
            sourcePixel.CopyTo(destinationPixel);
            for (var b = 0; b < channelBytes; b++)
            {
                destinationPixel[sourceBytesPerPixel + b] = (byte)(padValue >> (8 * b));
            }
        }
    }
}
