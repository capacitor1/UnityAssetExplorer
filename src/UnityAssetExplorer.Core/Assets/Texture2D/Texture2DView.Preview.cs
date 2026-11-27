using BCnEncoder.Decoder;
using BCnEncoder.Shared;
using CommunityToolkit.HighPerformance;
using UnityAssetExplorer.Core.IO;
using UnityAssetExplorer.Core.IO.Buffers;
using UnityAssetExplorer.Core.Preview;

namespace UnityAssetExplorer.Core.Assets.Texture2D;

public sealed partial class Texture2DView
{
    /// <summary>
    /// Samples a top-down region using an appropriate stored mip. Reads uncompressed pixels or
    /// BCn blocks through fixed windows; it never materializes the entire mip just to fit a view.
    /// </summary>
    public PreviewImagePixels ReadPreviewPixels(PreviewImageRequest request,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        EnsureDecodable();
        request.Validate(Info.Width, Info.Height);
        if (IsCrunch(Info.Format))
        {
            var dxt = DecodeCrunchDxt(0);
            var info = Info with { Format = CrunchBaseFormat(Info.Format), MipCount = 1 };
            using var memory = new MemorySource(dxt, dxt.Length, Info.Name);
            var decoded = new Texture2DView(info, memory, 0, dxt.Length, _decoding);
            return decoded.ReadPreviewPixels(request, cancellationToken);
        }
        if (GetMip0Size() < 0)
            throw new NotSupportedException($"Texture format {Info.Format} has no managed preview decoder.");
        if (CompressedTextureDecoders.IsSupported(Info.Format) &&
            (!CompressedTextureDecoders.IsBcnFormat(Info.Format) ||
             _decoding.BcDecoder == BcDecoderBackend.AssetRipper))
        {
            // ETC/ASTC/PVRTC/ATC/EAC are decoded as a whole mip by the managed library; sample the
            // already top-down RGBA32 result instead of materializing per-block windows. BCn keeps
            // its validated per-block fast path unless the optional AssetRipper backend is selected.
            return SampleTopDown(DecodeMip0(), Info.Width, Info.Height, request);
        }

        var width = Info.Width;
        var height = Info.Height;
        var level = 0;
        var offset = _dataOffset;
        var scale = 1d;
        var reduction = Math.Min(request.Width / request.OutputWidth, request.Height / request.OutputHeight);
        if (Info.MipCount < 0) throw new InvalidDataException("Texture mip count is negative.");
        var mipCount = Info.MipCount == 0 ? int.MaxValue : Info.MipCount;
        while (level + 1 < mipCount && (width > 1 || height > 1) && scale * 2 <= reduction)
        {
            offset = checked(offset + TextureFormatInfo.GetMip0Size(Info.Format, width, height));
            width = Math.Max(1, width / 2);
            height = Math.Max(1, height / 2);
            scale *= 2;
            level++;
        }
        var bytes = TextureFormatInfo.GetMip0Size(Info.Format, width, height);
        if (bytes < 0) throw new NotSupportedException($"Texture format {Info.Format} has no managed preview decoder.");
        SourceGuard.ValidateRange(offset - _dataOffset, bytes, _dataLength);
        var source = new PixelWindow(_dataSource.Slice(offset, bytes));
        var output = new byte[ArrayCapacity.Length(checked((long)request.OutputWidth * request.OutputHeight * 4))];
        var compression = Info.Format switch
        {
            TextureFormat.DXT1 => CompressionFormat.Bc1WithAlpha,
            TextureFormat.DXT5 => CompressionFormat.Bc3,
            TextureFormat.BC4 => CompressionFormat.Bc4,
            TextureFormat.BC5 => CompressionFormat.Bc5,
            TextureFormat.BC6H => CompressionFormat.Bc6U,
            TextureFormat.BC7 => CompressionFormat.Bc7,
            _ => CompressionFormat.Unknown,
        };
        var blockSize = Info.Format is TextureFormat.DXT1 or TextureFormat.BC4 ? 8 : 16;
        var blockWidth = (width + 3L) / 4;
        var pixelSize = compression == CompressionFormat.Unknown ? (int)(bytes / ((long)width * height)) : 0;
        var decoder = new BcDecoder();
        var blockPixels = new ColorRgba32[16];
        var hdrPixels = new ColorRgbFloat[16];
        var cachedBlocks = new Dictionary<int, byte[]>();
        var cachedRow = -1;
        Span<byte> input = stackalloc byte[16];
        for (var y = 0; y < request.OutputHeight; y++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            // Actual mip dimensions can round down; map normalized coordinates rather than
            // dividing by 2^level, which would drift on odd-sized textures.
            var sy = Math.Min(height - 1, (int)((request.Y + (y + 0.5) * request.Height / request.OutputHeight) * height / Info.Height));
            // Flip the logical pixel coordinate before choosing both the block and its texel.
            // Reversing only block rows leaves four-row stripes and includes padded texels when
            // height is not a multiple of four. Cache by the actual source block row as well.
            var sourceY = height - 1 - sy;
            var sourceBlockRow = sourceY / 4;
            if (sourceBlockRow != cachedRow) { cachedRow = sourceBlockRow; cachedBlocks.Clear(); }
            for (var x = 0; x < request.OutputWidth; x++)
            {
                if ((x & 255) == 0) cancellationToken.ThrowIfCancellationRequested();
                var sx = Math.Min(width - 1, (int)((request.X + (x + 0.5) * request.Width / request.OutputWidth) * width / Info.Width));
                var destination = output.AsSpan((y * request.OutputWidth + x) * 4, 4);
                if (compression == CompressionFormat.Unknown)
                {
                    source.Read(((long)sourceY * width + sx) * pixelSize, input[..pixelSize]);
                    PixelDecoders.Decode(Info.Format, input[..pixelSize], destination, 1, 1);
                    continue;
                }
                if (!cachedBlocks.TryGetValue(sx / 4, out var block))
                {
                    source.Read(((long)sourceBlockRow * blockWidth + sx / 4) * blockSize, input[..blockSize]);
                    block = new byte[64];
                    if (compression == CompressionFormat.Bc6U)
                    {
                        decoder.DecodeBlockHdr(input[..blockSize], compression, new Span2D<ColorRgbFloat>(hdrPixels, 4, 4));
                        for (var i = 0; i < 16; i++)
                        {
                            block[i * 4] = TonemapPreview(hdrPixels[i].r);
                            block[i * 4 + 1] = TonemapPreview(hdrPixels[i].g);
                            block[i * 4 + 2] = TonemapPreview(hdrPixels[i].b);
                            block[i * 4 + 3] = 255;
                        }
                    }
                    else
                    {
                        decoder.DecodeBlock(input[..blockSize], compression, new Span2D<ColorRgba32>(blockPixels, 4, 4));
                        for (var i = 0; i < 16; i++)
                        {
                            block[i * 4] = blockPixels[i].r;
                            block[i * 4 + 1] = blockPixels[i].g;
                            block[i * 4 + 2] = blockPixels[i].b;
                            block[i * 4 + 3] = blockPixels[i].a;
                        }
                    }
                    cachedBlocks.Add(sx / 4, block);
                }
                block.AsSpan(((sourceY % 4) * 4 + sx % 4) * 4, 4).CopyTo(destination);
            }
        }
        return new(output, request.OutputWidth, request.OutputHeight, level);
    }

    private static PreviewImagePixels SampleTopDown(byte[] rgba, int width, int height, PreviewImageRequest request)
    {
        var output = new byte[ArrayCapacity.Length(checked((long)request.OutputWidth * request.OutputHeight * 4))];
        for (var y = 0; y < request.OutputHeight; y++)
        {
            var sy = Math.Min(height - 1,
                (int)(request.Y + (y + 0.5) * request.Height / request.OutputHeight));
            for (var x = 0; x < request.OutputWidth; x++)
            {
                var sx = Math.Min(width - 1,
                    (int)(request.X + (x + 0.5) * request.Width / request.OutputWidth));
                rgba.AsSpan((sy * width + sx) * 4, 4)
                    .CopyTo(output.AsSpan((y * request.OutputWidth + x) * 4, 4));
            }
        }

        return new(output, request.OutputWidth, request.OutputHeight, 0);
    }

    private static byte TonemapPreview(float value)
    {
        if (!float.IsFinite(value) || value <= 0) return 0;
        return (byte)Math.Clamp(MathF.Pow(value / (1 + value), 1f / 2.2f) * 255, 0, 255);
    }

    private sealed class PixelWindow(IRandomAccessSource source)
    {
        private readonly byte[] _buffer = new byte[64 << 10];
        private long _offset = -1;
        private int _count;
        public void Read(long offset, Span<byte> destination)
        {
            SourceGuard.ValidateRange(offset, destination.Length, source.Length);
            while (!destination.IsEmpty)
            {
                if (offset < _offset || offset >= _offset + _count)
                {
                    _offset = offset / _buffer.Length * _buffer.Length;
                    _count = (int)Math.Min(_buffer.Length, source.Length - _offset);
                    source.ReadExactly(_offset, _buffer.AsSpan(0, _count));
                }
                var index = (int)(offset - _offset);
                var count = Math.Min(destination.Length, _count - index);
                _buffer.AsSpan(index, count).CopyTo(destination);
                destination = destination[count..];
                offset += count;
            }
        }
    }
}
