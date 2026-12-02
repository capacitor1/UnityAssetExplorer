using System.Buffers.Binary;

namespace UnityAssetExplorer.Core.Assets.Texture3D;

/// <summary>
/// Minimal KTX2 writer for volume textures. The level layout is z-slice major with top-down rows;
/// VkFormat carries the GPU format when one exists, and the DFD describes the exact channels for
/// alpha/luminance formats that Vulkan has no format for.
/// </summary>
internal static class Ktx2Writer
{
    private static readonly byte[] Identifier = [0xAB, 0x4B, 0x54, 0x58, 0x20, 0x32, 0x30, 0xBB, 0x0D, 0x0A, 0x1A, 0x0A];

    private const int HeaderSize = 80;
    private const int LevelIndexSize = 24;

    public static void Write(Texture3DView view, Stream output, CancellationToken cancellationToken)
    {
        var format = view.ExportFormat;
        var decodedVolume = view.Format.IsBlockCompressed;
        var mipCount = view.EffectiveMipCount;
        var dfd = BuildDataFormatDescriptor(format);
        var dfdOffset = Align(HeaderSize + (long)mipCount * LevelIndexSize, 4);
        var alignment = LevelAlignment(format.BytesPerPixel);
        var dataStart = Align(dfdOffset + dfd.Length, alignment);
        var offsets = new long[mipCount];
        var lengths = new long[mipCount];
        var position = dataStart;
        for (var level = 0; level < mipCount; level++)
        {
            offsets[level] = Align(position, alignment);
            lengths[level] = decodedVolume
                ? checked((long)view.MipWidth(level) * view.MipHeight(level) * view.MipDepth(level) * 4)
                : view.MipSize(level);
            position = checked(offsets[level] + lengths[level]);
        }

        var header = new byte[checked((int)(HeaderSize + (long)mipCount * LevelIndexSize))];
        Identifier.CopyTo(header, 0);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(12), format.VkFormat);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(16), format.VkFormat == 0 ? 1u : (uint)format.TypeSize);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(20), (uint)view.MipWidth(0));
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(24), (uint)view.MipHeight(0));
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(28), (uint)view.MipDepth(0));
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(32), 0); // layerCount (not an array)
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(36), 1); // faceCount
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(40), (uint)mipCount);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(44), 0); // supercompressionScheme
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(48), (uint)dfdOffset);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(52), (uint)dfd.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(56), 0); // kvdByteOffset
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(60), 0); // kvdByteLength
        BinaryPrimitives.WriteUInt64LittleEndian(header.AsSpan(64), 0); // sgdByteOffset
        BinaryPrimitives.WriteUInt64LittleEndian(header.AsSpan(72), 0); // sgdByteLength
        for (var level = 0; level < mipCount; level++)
        {
            var entry = header.AsSpan(HeaderSize + level * LevelIndexSize, LevelIndexSize);
            BinaryPrimitives.WriteUInt64LittleEndian(entry, (ulong)offsets[level]);
            BinaryPrimitives.WriteUInt64LittleEndian(entry[8..], (ulong)lengths[level]);
            BinaryPrimitives.WriteUInt64LittleEndian(entry[16..], (ulong)lengths[level]);
        }

        output.Write(header);
        WritePadding(output, dfdOffset - header.Length);
        output.Write(dfd);
        WritePadding(output, dataStart - (dfdOffset + dfd.Length));

        var rowBytes = view.RowBytes(0);
        var buffer = new byte[rowBytes];
        for (var level = 0; level < mipCount; level++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            WritePadding(output, offsets[level] - position);
            position = offsets[level];
            var levelWidth = view.MipWidth(level);
            var levelHeight = view.MipHeight(level);
            var levelDepth = view.MipDepth(level);
            if (decodedVolume)
            {
                var slice = new byte[checked(levelWidth * levelHeight * 4)];
                for (var index = 0; index < levelDepth; index++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    view.ReadDecodedSlice(level, index, slice, cancellationToken);
                    output.Write(slice);
                }

                position = checked(position + lengths[level]);
                continue;
            }

            rowBytes = checked(levelWidth * format.BytesPerPixel);
            for (var slice = 0; slice < levelDepth; slice++)
            {
                for (var row = 0; row < levelHeight; row++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    view.ReadTopDownRow(level, slice, row, buffer.AsSpan(0, rowBytes), cancellationToken);
                    output.Write(buffer, 0, rowBytes);
                }
            }

            position = checked(position + lengths[level]);
        }
    }

    private static void WritePadding(Stream output, long count)
    {
        if (count <= 0) return;
        var padding = new byte[(int)Math.Min(count, 4096)];
        while (count > 0)
        {
            var chunk = (int)Math.Min(count, padding.Length);
            output.Write(padding, 0, chunk);
            count -= chunk;
        }
    }

    private static long Align(long value, int alignment)
        => (value + alignment - 1) / alignment * alignment;

    private static int LevelAlignment(int bytesPerPixel)
    {
        var a = 4;
        var b = bytesPerPixel;
        while (b != 0)
        {
            (a, b) = (b, a % b);
        }

        return 4 / a * bytesPerPixel;
    }

    private static byte[] BuildDataFormatDescriptor(Texture3DFormatInfo format)
    {
        var samples = format.Samples;
        var blockSize = 24 + 16 * samples.Count;
        var dfd = new byte[4 + blockSize];
        BinaryPrimitives.WriteUInt32LittleEndian(dfd, (uint)dfd.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(dfd.AsSpan(4), 0); // vendorId = Khronos
        BinaryPrimitives.WriteUInt16LittleEndian(dfd.AsSpan(6), 0); // descriptorType = basic format
        BinaryPrimitives.WriteUInt16LittleEndian(dfd.AsSpan(8), 2); // version 1.3/1.4
        BinaryPrimitives.WriteUInt16LittleEndian(dfd.AsSpan(10), (ushort)blockSize);
        dfd[12] = 1; // KHR_DF_MODEL_RGBSDA
        dfd[13] = 1; // KHR_DF_PRIMARIES_BT709
        dfd[14] = format.IsSrgb ? (byte)2 : (byte)1; // SRGB or LINEAR
        dfd[15] = 0; // alpha straight
        // texelBlockDimension[0..3] stay zero for uncompressed texels.
        dfd[20] = (byte)format.BytesPerPixel; // bytesPlane0
        // bytesPlane1..7 stay zero.

        var specialRgb9e5 = format.Format == Texture3DGraphicsFormat.E5B9G9R9UfloatPack32;
        for (var index = 0; index < samples.Count; index++)
        {
            var sample = samples[index];
            byte channel = sample.Channel == 3 ? (byte)15 : sample.Channel;
            byte qualifiers = sample.Type switch
            {
                Texture3DSampleType.Snorm or Texture3DSampleType.SInt => 0x40,
                Texture3DSampleType.Float => 0xC0,
                Texture3DSampleType.UFloat => 0x80,
                _ => 0,
            };
            if (format.IsSrgb && sample.Channel == 3)
            {
                qualifiers |= 0x10; // alpha stays linear in an sRGB format
            }

            var lower = 0u;
            var upper = 0u;
            if (specialRgb9e5)
            {
                if ((index & 1) != 0)
                {
                    qualifiers |= 0x20; // shared exponent
                    lower = 15;
                    upper = 31;
                }
                else
                {
                    upper = 8448;
                }
            }
            else
            {
                (lower, upper) = SampleRange(sample);
            }

            var entry = dfd.AsSpan(28 + index * 16, 16);
            var word = (uint)(sample.BitOffset | ((sample.BitLength - 1) << 16) | ((channel | qualifiers) << 24));
            BinaryPrimitives.WriteUInt32LittleEndian(entry, word);
            BinaryPrimitives.WriteUInt32LittleEndian(entry[4..], 0);
            BinaryPrimitives.WriteUInt32LittleEndian(entry[8..], lower);
            BinaryPrimitives.WriteUInt32LittleEndian(entry[12..], upper);
        }

        return dfd;
    }

    private static (uint Lower, uint Upper) SampleRange(Texture3DChannelSample sample)
    {
        var bits = sample.BitLength;
        switch (sample.Type)
        {
            case Texture3DSampleType.Unorm:
            case Texture3DSampleType.UInt:
                return (0, bits >= 32 ? uint.MaxValue : (1u << bits) - 1);
            case Texture3DSampleType.Snorm:
            case Texture3DSampleType.SInt:
                var top = (1u << (bits - 1)) - 1;
                return (unchecked(~top + 1), top);
            case Texture3DSampleType.Float:
                return (unchecked((uint)BitConverter.SingleToInt32Bits(-1f)),
                    unchecked((uint)BitConverter.SingleToInt32Bits(1f)));
            case Texture3DSampleType.UFloat:
                return (0, unchecked((uint)BitConverter.SingleToInt32Bits(1f)));
            default:
                return (0, 0);
        }
    }
}
