using System.Buffers.Binary;
using UnityAssetExplorer.Core.Assets.Texture2D;
using UnityAssetExplorer.Core.IO.Buffers;
using UnityAssetExplorer.Core.Preview;

namespace UnityAssetExplorer.Core.Assets.Texture3D;

public sealed partial class Texture3DView
{
    // A slider drag cancels and re-issues reads. Raw slices have no shared state; only the decoded
    // block cache is shared, and it is guarded so a canceled decode cannot leave a half-written
    // buffer visible to the next request.
    private readonly Lock _previewGate = new();
    private byte[]? _previewSlice;
    private int _previewSliceLevel = -1;
    private int _previewSliceIndex = -1;

    /// <summary>
    /// Samples one mip-0 depth slice at the requested display rectangle. Only displayed pixels are
    /// read, and the serialized bottom-up rows are flipped here, so the viewer receives top-down RGBA.
    /// </summary>
    public PreviewImagePixels ReadSlicePixels(int slice, PreviewImageRequest request,
        CancellationToken cancellationToken = default)
    {
        EnsureDecodable();
        var width = Info.Width;
        var height = Info.Height;
        if ((uint)slice >= (uint)Info.Depth) throw new ArgumentOutOfRangeException(nameof(slice));
        request.Validate(width, height);
        return Format.IsBlockCompressed
            ? ReadBlockCompressedSlice(slice, request, cancellationToken)
            : ReadRawSlice(slice, request, cancellationToken);
    }

    private PreviewImagePixels ReadRawSlice(int slice, PreviewImageRequest request,
        CancellationToken cancellationToken)
    {
        var width = Info.Width;
        var height = Info.Height;
        var output = new byte[ArrayCapacity.Length(checked((long)request.OutputWidth * request.OutputHeight * 4))];
        var bpp = Format.BytesPerPixel;
        var mipWidth = _mipWidths[0];
        var mipHeight = _mipHeights[0];
        var window = new SliceReadWindow(_dataSource);
        Span<byte> pixel = stackalloc byte[16];
        var sourcePixel = pixel[..bpp];
        var sliceOffset = _mipOffsets[0] + (long)slice * mipWidth * mipHeight * bpp;

        for (var y = 0; y < request.OutputHeight; y++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var sy = Math.Min(height - 1,
                (int)(request.Y + (y + 0.5) * request.Height / request.OutputHeight));
            var sourceY = mipHeight - 1 - sy;
            var rowStart = checked((int)((long)y * request.OutputWidth * 4));
            var sourceRow = checked(sliceOffset + (long)sourceY * mipWidth * bpp);
            for (var x = 0; x < request.OutputWidth; x++)
            {
                if ((x & 255) == 0) cancellationToken.ThrowIfCancellationRequested();
                var sx = Math.Min(width - 1,
                    (int)(request.X + (x + 0.5) * request.Width / request.OutputWidth));
                var destination = output.AsSpan(rowStart + x * 4, 4);
                window.Read(checked(_dataOffset + sourceRow + (long)sx * bpp), sourcePixel);
                DecodePixel(sourcePixel, destination);
            }
        }

        return new(output, request.OutputWidth, request.OutputHeight);
    }

    /// <summary>
    /// Slice sampling for block-compressed volumes. Blocks cannot be addressed per pixel, so the
    /// selected slice is decoded once into a reusable top-down RGBA buffer and the request only
    /// walks the visible region. The buffer is reused across slider steps to avoid large per-frame
    /// allocations while dragging.
    /// </summary>
    private PreviewImagePixels ReadBlockCompressedSlice(int slice, PreviewImageRequest request,
        CancellationToken cancellationToken)
    {
        var width = Info.Width;
        var height = Info.Height;
        var output = new byte[ArrayCapacity.Length(checked((long)request.OutputWidth * request.OutputHeight * 4))];
        var mipWidth = _mipWidths[0];
        var mipHeight = _mipHeights[0];
        if (slice >= _mipDepths[0])
        {
            return new(output, request.OutputWidth, request.OutputHeight);
        }

        var required = checked(mipWidth * mipHeight * 4);
        byte[] decoded;
        lock (_previewGate)
        {
            if (_previewSlice is null || _previewSlice.Length < required)
            {
                _previewSlice = new byte[required];
                _previewSliceLevel = -1;
                _previewSliceIndex = -1;
            }

            if (_previewSliceLevel != 0 || _previewSliceIndex != slice)
            {
                // Mark the cache invalid before decoding: a canceled decode must never leave a
                // half-written buffer that a later read would treat as the requested slice.
                _previewSliceLevel = -1;
                _previewSliceIndex = -1;
                ReadDecodedSlice(0, slice, _previewSlice, cancellationToken);
                _previewSliceLevel = 0;
                _previewSliceIndex = slice;
            }

            decoded = _previewSlice;
            for (var y = 0; y < request.OutputHeight; y++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var sy = Math.Min(height - 1,
                    (int)(request.Y + (y + 0.5) * request.Height / request.OutputHeight));
                var rowStart = checked((int)((long)y * request.OutputWidth * 4));
                for (var x = 0; x < request.OutputWidth; x++)
                {
                    if ((x & 255) == 0) cancellationToken.ThrowIfCancellationRequested();
                    var sx = Math.Min(width - 1,
                        (int)(request.X + (x + 0.5) * request.Width / request.OutputWidth));
                    var index = checked(((long)sy * mipWidth + sx) * 4);
                    decoded.AsSpan((int)index, 4).CopyTo(output.AsSpan(rowStart + x * 4, 4));
                }
            }
        }

        return new(output, request.OutputWidth, request.OutputHeight);
    }    private void DecodePixel(ReadOnlySpan<byte> source, Span<byte> destination)
    {
        if (Format.Decoder is { } decoder)
        {
            switch (decoder)
            {
                case TextureFormat.RGB24_SIGNED:
                    DecodeSigned(source, destination, 1, 3);
                    return;
                case TextureFormat.RGBA32_SIGNED:
                    DecodeSigned(source, destination, 1, 4);
                    return;
                case TextureFormat.RG32_SIGNED:
                    DecodeSigned(source, destination, 2, 2);
                    return;
                case TextureFormat.RGB48_SIGNED:
                    DecodeSigned(source, destination, 2, 3);
                    return;
                case TextureFormat.RGBA64_SIGNED:
                    DecodeSigned(source, destination, 2, 4);
                    return;
            }

            PixelDecoders.Decode(decoder, source, destination, 1, 1);
            return;
        }

        if (Format.Format is Texture3DGraphicsFormat.R16G16B16Sfloat or
            Texture3DGraphicsFormat.R32G32B32Sfloat)
        {
            DecodeRgbFloats(source, destination, Format.Format == Texture3DGraphicsFormat.R16G16B16Sfloat);
            return;
        }

        var value = source.Length >= 2 ? BinaryPrimitives.ReadUInt16LittleEndian(source) : (ushort)0;
        switch (Format.Packed)
        {
            case Texture3DPackedKind.Bgr24:
                destination[0] = source[2];
                destination[1] = source[1];
                destination[2] = source[0];
                destination[3] = 255;
                break;
            case Texture3DPackedKind.B4G4R4A4:
                destination[0] = Expand((value >> 4) & 0xF, 4);
                destination[1] = Expand((value >> 8) & 0xF, 4);
                destination[2] = Expand((value >> 12) & 0xF, 4);
                destination[3] = Expand(value & 0xF, 4);
                break;
            case Texture3DPackedKind.B5G6R5:
                destination[0] = Expand(value & 0x1F, 5);
                destination[1] = Expand((value >> 5) & 0x3F, 6);
                destination[2] = Expand((value >> 11) & 0x1F, 5);
                destination[3] = 255;
                break;
            case Texture3DPackedKind.R5G5B5A1:
                destination[0] = Expand((value >> 11) & 0x1F, 5);
                destination[1] = Expand((value >> 6) & 0x1F, 5);
                destination[2] = Expand((value >> 1) & 0x1F, 5);
                destination[3] = Expand(value & 1, 1);
                break;
            case Texture3DPackedKind.B5G5R5A1:
                destination[0] = Expand((value >> 1) & 0x1F, 5);
                destination[1] = Expand((value >> 6) & 0x1F, 5);
                destination[2] = Expand((value >> 11) & 0x1F, 5);
                destination[3] = Expand(value & 1, 1);
                break;
            case Texture3DPackedKind.A1R5G5B5:
                destination[0] = Expand((value >> 10) & 0x1F, 5);
                destination[1] = Expand((value >> 5) & 0x1F, 5);
                destination[2] = Expand(value & 0x1F, 5);
                destination[3] = Expand((value >> 15) & 1, 1);
                break;
            default:
                throw new NotSupportedException(
                    $"Texture3D GraphicsFormat {Format.Name} has no managed preview decoder.");
        }
    }

    private static void DecodeRgbFloats(ReadOnlySpan<byte> source, Span<byte> destination, bool half)
    {
        var componentBytes = half ? 2 : 4;
        for (var channel = 0; channel < 3; channel++)
        {
            var offset = channel * componentBytes;
            var value = half
                ? (float)BitConverter.UInt16BitsToHalf(BinaryPrimitives.ReadUInt16LittleEndian(source[offset..]))
                : BinaryPrimitives.ReadSingleLittleEndian(source[offset..]);
            destination[channel] = float.IsFinite(value)
                ? (byte)Math.Clamp(value * 255f, 0f, 255f)
                : (byte)0;
        }

        destination[3] = 255;
    }

    private static void DecodeSigned(ReadOnlySpan<byte> source, Span<byte> destination, int componentBytes,
        int channels)
    {
        for (var channel = 0; channel < channels; channel++)
        {
            var value = componentBytes == 1
                ? (sbyte)source[channel]
                : BinaryPrimitives.ReadInt16LittleEndian(source[(channel * 2)..]);
            destination[channel] = componentBytes == 1
                ? (byte)(value + 128)
                : (byte)((value + 32768) >> 8);
        }

        switch (channels)
        {
            case 1:
                destination[1] = destination[2] = destination[0];
                destination[3] = 255;
                break;
            case 2:
                destination[2] = 0;
                destination[3] = 255;
                break;
            case 3:
                destination[3] = 255;
                break;
        }
    }

    private static byte Expand(int value, int bits)
    {
        var maximum = (1u << bits) - 1;
        return (byte)(((uint)value * 255u + maximum / 2) / maximum);
    }
}
