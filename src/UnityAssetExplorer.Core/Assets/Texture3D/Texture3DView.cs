using UnityAssetExplorer.Core.Assets.Common;
using UnityAssetExplorer.Core.Assets.Texture2D;
using UnityAssetExplorer.Core.Formats.SerializedFile;
using UnityAssetExplorer.Core.IO;
using UnityAssetExplorer.Core.IO.Buffers;
using UnityAssetExplorer.Core.Plugins;
using UnityAssetExplorer.Core.Session;

namespace UnityAssetExplorer.Core.Assets.Texture3D;

/// <summary>Serialized <c>Texture3D</c> header facts (class id 117).</summary>
public sealed record Texture3DInfo(
    string Name,
    int Width,
    int Height,
    int Depth,
    int FormatValue,
    string FormatName,
    int MipCount,
    bool IsReadable,
    long DataSize,
    int InlineDataSize,
    string? StreamPath,
    long StreamOffset,
    uint StreamSize,
    int FilterMode,
    int AnisotropicLevel,
    float MipMapBias,
    int WrapU,
    int WrapV,
    int WrapW);

/// <summary>
/// A Texture3D header plus a lazy handle to its image data.
/// <para>
/// <c>m_Format</c> is Unity's native <c>GraphicsFormat</c> (not <c>TextureFormat</c>). Image data
/// is packed mip by mip, then front-to-back slice by slice, then bottom-up row by row. Exports
/// flip each slice to top-down and keep every mip; the preview shows one mip-0 depth slice at a time.
/// </para>
/// </summary>
public sealed partial class Texture3DView
{
    private readonly IRandomAccessSource _dataSource;
    private readonly long _dataOffset;
    private readonly long _dataLength;
    private readonly long[] _mipOffsets;
    private readonly long[] _mipSizes;
    private readonly int[] _mipWidths;
    private readonly int[] _mipHeights;
    private readonly int[] _mipDepths;

    private Texture3DView(Texture3DInfo info, Texture3DFormatInfo format, IRandomAccessSource dataSource,
        long dataOffset, long dataLength)
    {
        Info = info;
        Format = format;
        _dataSource = dataSource;
        _dataOffset = dataOffset;
        _dataLength = dataLength;

        var mipCount = ResolveMipCount(info);
        _mipOffsets = new long[mipCount];
        _mipSizes = new long[mipCount];
        _mipWidths = new int[mipCount];
        _mipHeights = new int[mipCount];
        _mipDepths = new int[mipCount];
        long offset = 0;
        try
        {
            for (var level = 0; level < mipCount; level++)
            {
                var width = Math.Max(1, info.Width >> level);
                var height = Math.Max(1, info.Height >> level);
                var depth = Math.Max(1, info.Depth >> level);
                var size = format.IsBlockCompressed
                    ? checked(BlockSliceSize(format, width, height) * depth)
                    : checked((long)width * height * depth * format.BytesPerPixel);
                _mipOffsets[level] = offset;
                _mipSizes[level] = size;
                _mipWidths[level] = width;
                _mipHeights[level] = height;
                _mipDepths[level] = depth;
                offset = checked(offset + size);
            }
        }
        catch (OverflowException ex)
        {
            throw new InvalidDataException(
                $"Texture3D '{info.Name}' mip dimensions overflow for {info.Width}x{info.Height}x{info.Depth}.",
                ex);
        }

        if (dataLength < offset)
        {
            throw new InvalidDataException(
                $"Texture3D '{info.Name}' has 0x{dataLength:X} data bytes but {mipCount} mip level(s) need 0x{offset:X}.");
        }

        // The serialized m_DataSize counts every mip. A mismatch means the format mapping or the
        // header parse is wrong; never reinterpret the bytes silently.
        if (info.DataSize > 0 && info.DataSize != offset)
        {
            throw new InvalidDataException(
                $"Texture3D '{info.Name}' declares m_DataSize {info.DataSize} but its {format.Name} mip chain needs {offset} bytes.");
        }
    }

    public Texture3DInfo Info { get; }

    public Texture3DFormatInfo Format { get; }

    /// <summary>Plugin-owned private fields; Core consumers never inspect this bag.</summary>
    public AssetExtensionBag Extensions { get; } = new();

    public int EffectiveMipCount => _mipSizes.Length;

    internal int MipWidth(int level) => _mipWidths[level];

    internal int MipHeight(int level) => _mipHeights[level];

    internal int MipDepth(int level) => _mipDepths[level];

    internal long MipSize(int level) => _mipSizes[level];

    public static Texture3DView Read(AssetEntry entry)
        => AssetReadDispatcher.Read(entry, () => ReadStandard(entry));

    public static Texture3DView ReadStandard(AssetEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        if (entry.ClassId != (int)ClassId.Texture3D)
        {
            throw new InvalidDataException($"Object {entry.PathId} is not a Texture3D.");
        }

        var objectSource = entry.Open();
        var order = entry.File.Index.Header.Endianess == 0 ? ByteOrder.LittleEndian : ByteOrder.BigEndian;
        var cursor = new SourceCursor(objectSource, 0, objectSource.Length, order);
        var version = UnityVersion.Parse(entry.File.UnityVersion);
        var major = version.Major;
        var minor = version.Minor;

        if (entry.File.TargetPlatform == -2)
        {
            cursor.Skip(4); // m_ObjectHideFlags
            var pptrSize = 4 + (entry.File.Index.Header.Version < 14 ? 4 : 8);
            cursor.Skip(pptrSize * 2L);
        }

        var name = cursor.ReadAlignedString();
        var hasTypeTree = entry.HasTypeTree;
        bool Field(string fieldName, bool fallback) => hasTypeTree ? entry.HasTypeField(fieldName) : fallback;

        var hasFallbackFields = (major > 2017 || (major == 2017 && minor >= 2)) &&
            (major < 2023 || (major == 2023 && minor < 2));
        if (Field("m_ForcedFallbackFormat", hasFallbackFields))
        {
            cursor.Skip(4); // m_ForcedFallbackFormat
            cursor.Skip(1); // m_DownscaleFallback
        }

        if (Field("m_IsAlphaChannelOptional", major > 2020 || (major == 2020 && minor >= 2)))
        {
            cursor.Skip(1); // m_IsAlphaChannelOptional
        }

        cursor.Align(4);

        var hasColorSpace = major > 2019 || (major == 2019 && minor >= 1);
        if (Field("m_ColorSpace", hasColorSpace))
        {
            cursor.Skip(4); // m_ColorSpace (stored separately from the GraphicsFormat)
        }

        var formatValue = cursor.ReadInt32();
        var width = cursor.ReadInt32();
        var height = cursor.ReadInt32();
        var depth = cursor.ReadInt32();

        int mipCount;
        if (major < 5 || (major == 5 && minor < 2))
        {
            mipCount = cursor.ReadBoolean() ? 0 : 1;
        }
        else
        {
            mipCount = cursor.ReadInt32();
        }

        var dataSize = (long)cursor.ReadUInt32();

        // GLTextureSettings. Before 2017 there is a single m_WrapMode instead of U/V/W.
        var filterMode = cursor.ReadInt32();
        var anisotropicLevel = cursor.ReadInt32();
        var mipMapBias = cursor.ReadSingle();
        int wrapU;
        int wrapV;
        int wrapW;
        if (major >= 2017)
        {
            wrapU = cursor.ReadInt32();
            wrapV = cursor.ReadInt32();
            wrapW = cursor.ReadInt32();
        }
        else
        {
            wrapU = wrapV = wrapW = cursor.ReadInt32();
        }

        // Some forks (Endfield) add m_TextureGroup; the TypeTree is authoritative when present.
        if (Field("m_TextureGroup", false))
        {
            cursor.Skip(4);
        }

        // Petit Planet appends a global-trilinear-setting Int32 to the shared texture settings.
        if (Field("m_UseGlobalTrilinearSetting", entry.Hints.GetBool(TextureLayoutHints.HasGlobalTrilinearSetting)))
        {
            cursor.Skip(4); // m_UseGlobalTrilinearSetting
            cursor.Align(4);
        }

        var hasUsageMode = major > 2020 || (major == 2020 && minor >= 2);
        if (Field("m_UsageMode", hasUsageMode))
        {
            cursor.Skip(4); // m_UsageMode
        }

        var isReadable = true;
        if (Field("m_IsReadable", major > 2 || (major == 2 && minor >= 6)))
        {
            isReadable = cursor.ReadBoolean();
        }

        cursor.Align(4);
        var inlineDataSize = cursor.ReadInt32();
        var inlineDataOffset = cursor.Position;
        if (inlineDataSize < 0 || inlineDataSize > cursor.Remaining)
        {
            throw new InvalidDataException(
                $"Texture3D '{name}' inline data size {inlineDataSize} exceeds the remaining {cursor.Remaining} bytes.");
        }
        cursor.Skip(inlineDataSize);

        string? streamPath = null;
        long streamOffset = 0;
        uint streamSize = 0;
        if (Field("m_StreamData", major > 5 || (major == 5 && minor >= 6)))
        {
            streamOffset = (entry.Hints.FindBool(TextureLayoutHints.StreamingOffset64Bit) ?? major >= 2020)
                ? cursor.ReadInt64()
                : cursor.ReadUInt32();
            streamSize = cursor.ReadUInt32();
            streamPath = cursor.ReadAlignedString();
        }

        if (!Texture3DFormats.TryGet(formatValue, out var format))
        {
            throw new NotSupportedException(
                $"Texture3D '{name}' uses GraphicsFormat {formatValue}; this build has no volume reader for it. " +
                "Use Export/Raw to preserve the serialized pixels.");
        }

        if (width < 0 || height < 0 || depth < 0)
        {
            throw new InvalidDataException(
                $"Texture3D '{name}' dimensions {width}x{height}x{depth} are invalid.");
        }

        var info = new Texture3DInfo(
            name,
            width,
            height,
            depth,
            formatValue,
            format.Name,
            mipCount,
            isReadable,
            dataSize,
            inlineDataSize,
            streamPath,
            streamOffset,
            streamSize,
            filterMode,
            anisotropicLevel,
            mipMapBias,
            wrapU,
            wrapV,
            wrapW);

        if (!string.IsNullOrEmpty(streamPath))
        {
            var external = entry.File.ResolveExternal(streamPath);
            if (external is null)
            {
                throw new FileNotFoundException($"Streaming resource '{streamPath}' was not found.", streamPath);
            }

            if (streamOffset < 0 || streamOffset > external.Length ||
                streamSize > external.Length - streamOffset)
            {
                throw new InvalidDataException(
                    $"Texture3D '{name}' stream range 0x{streamOffset:X}+0x{streamSize:X} is outside '{streamPath}'.");
            }

            return new Texture3DView(info, format, external, streamOffset, streamSize);
        }

        return new Texture3DView(info, format, objectSource, inlineDataOffset, inlineDataSize);
    }

    /// <summary>Copies one top-down row of a mip slice; the caller supplies a row-sized buffer.</summary>
    internal void ReadTopDownRow(int level, int slice, int topDownRow, Span<byte> destination,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (Format.IsBlockCompressed)
        {
            throw new InvalidOperationException(
                "Block-compressed volumes are read per decoded slice, not per row.");
        }
        var width = _mipWidths[level];
        var height = _mipHeights[level];
        var depth = _mipDepths[level];
        var rowBytes = checked(width * Format.BytesPerPixel);
        if (destination.Length < rowBytes)
        {
            throw new ArgumentException($"Row buffer needs {rowBytes} bytes, got {destination.Length}.", nameof(destination));
        }

        if ((uint)slice >= (uint)depth) throw new ArgumentOutOfRangeException(nameof(slice));
        if ((uint)topDownRow >= (uint)height) throw new ArgumentOutOfRangeException(nameof(topDownRow));

        var sourceRow = height - 1 - topDownRow;
        var sliceOffset = checked(_mipOffsets[level] + (long)slice * rowBytes * height);
        var rowOffset = checked(sliceOffset + (long)sourceRow * rowBytes);
        SourceGuard.ValidateRange(rowOffset, rowBytes, _dataLength);
        _dataSource.ReadExactly(_dataOffset + rowOffset, destination[..rowBytes]);
    }

    /// <summary>Serialized bytes of one slice in a level (compressed blocks or raw pixels).</summary>
    private static long BlockSliceSize(Texture3DFormatInfo format, int width, int height)
    {
        var decoder = format.Decoder
            ?? throw new InvalidDataException($"Texture3D format {format.Name} declares no pixel decoder.");
        var size = TextureFormatInfo.GetMip0Size(decoder, width, height);
        if (size <= 0)
            throw new InvalidDataException(
                $"Texture3D format {format.Name} has no block layout for {width}x{height}.");
        return size;
    }

    /// <summary>Row width in bytes of the exported/decoded slice (RGBA32 for block formats).</summary>
    internal int RowBytes(int level)
        => Format.IsBlockCompressed ? checked(_mipWidths[level] * 4) : checked(_mipWidths[level] * Format.BytesPerPixel);

    /// <summary>
    /// Decodes one block-compressed slice into top-down RGBA32. The serialized slice is
    /// bottom-up, so the managed decoders' single flip is exactly what exporters and the slice
    /// preview need; no per-block row guessing is involved.
    /// </summary>
    internal void ReadDecodedSlice(int level, int slice, Span<byte> destination,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var decoder = Format.Decoder
            ?? throw new NotSupportedException($"Texture3D format {Format.Name} has no pixel decoder.");
        var width = _mipWidths[level];
        var height = _mipHeights[level];
        var depth = _mipDepths[level];
        if ((uint)slice >= (uint)depth) throw new ArgumentOutOfRangeException(nameof(slice));
        var required = checked(width * height * 4);
        if (destination.Length < required)
            throw new ArgumentException($"Slice buffer needs {required} bytes, got {destination.Length}.", nameof(destination));

        var sliceBytes = checked((int)BlockSliceSize(Format, width, height));
        var payload = new byte[sliceBytes];
        var offset = checked(_mipOffsets[level] + (long)slice * sliceBytes);
        SourceGuard.ValidateRange(offset, sliceBytes, _dataLength);
        _dataSource.ReadExactly(_dataOffset + offset, payload);
        CompressedTextureDecoders.Decode(decoder, payload, destination[..required], width, height);
    }

    /// <summary>
    /// Format the exporters must declare. Block-compressed volumes are written as the decoded
    /// RGBA8 volume they actually contain after the orientation-correct decode.
    /// </summary>
    internal Texture3DFormatInfo ExportFormat => Format.IsBlockCompressed
        ? Texture3DFormats.Get((int)(Format.IsSrgb
            ? Texture3DGraphicsFormat.R8G8B8A8Srgb
            : Texture3DGraphicsFormat.R8G8B8A8Unorm))
        : Format;

    /// <summary>Writes a standalone DDS or KTX2 file. Every mip, slice and row is preserved.</summary>
    public void Export(string path, Texture3DExportFormat format, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        EnsureDecodable();
        var directory = Path.GetDirectoryName(Path.GetFullPath(path));
        if (directory is not null)
        {
            Directory.CreateDirectory(directory);
        }

        using var output = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16);
        if (format == Texture3DExportFormat.Ktx2)
        {
            Ktx2Writer.Write(this, output, cancellationToken);
        }
        else
        {
            DdsWriter.Write(this, output, cancellationToken);
        }
    }

    private static int ResolveMipCount(Texture3DInfo info)
    {
        var maxCount = MaxMipCount(info);
        if (info.MipCount > 0)
        {
            if (info.MipCount > maxCount)
            {
                throw new InvalidDataException(
                    $"Texture3D '{info.Name}' declares {info.MipCount} mip levels but " +
                    $"{info.Width}x{info.Height}x{info.Depth} can only have {maxCount}.");
            }

            return info.MipCount;
        }

        return maxCount;
    }

    private static int MaxMipCount(Texture3DInfo info)
    {
        var largest = Math.Max(info.Width, Math.Max(info.Height, info.Depth));
        var count = 1;
        while (largest > 1)
        {
            largest >>= 1;
            count++;
        }

        return count;
    }

    /// <summary>
    /// A 0-in-any-axis texture is a runtime placeholder, not corruption: it parses but has no
    /// pixels to preview or export.
    /// </summary>
    private void EnsureDecodable()
    {
        if (Info.Width <= 0 || Info.Height <= 0 || Info.Depth <= 0)
        {
            throw new EmptyAssetException(
                $"Texture3D '{Info.Name}' has no pixels ({Info.Width}x{Info.Height}x{Info.Depth}).");
        }
    }

    /// <summary>A small seek-friendly reader so per-pixel slice sampling does not issue syscalls.
    /// One instance per read call: the slider cancels and re-issues reads, so sharing a buffer
    /// across overlapping workers would corrupt pixels.</summary>
    private sealed class SliceReadWindow(IRandomAccessSource source)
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
