using BCnEncoder.Shared;
using KevInc.CrnLib;
using UnityAssetExplorer.Core.Assets.Common;
using UnityAssetExplorer.Core.Formats.SerializedFile;
using UnityAssetExplorer.Core.IO;
using UnityAssetExplorer.Core.IO.Buffers;
using UnityAssetExplorer.Core.Plugins;
using UnityAssetExplorer.Core.Session;

namespace UnityAssetExplorer.Core.Assets.Texture2D;

public sealed record Texture2DInfo(
    string Name,
    int Width,
    int Height,
    TextureFormat Format,
    int MipCount,
    bool IsReadable,
    int CompleteImageSize,
    int ImageDataSize,
    string? StreamPath,
    long StreamOffset,
    uint StreamSize,
    int FilterMode = 0,
    int AnisotropicLevel = 0,
    float MipMapBias = 0,
    int WrapMode = 0);

/// <summary>
/// A Texture2D header plus a lazy handle to its image data. Only mip 0 is decoded for preview
/// and PNG/HDR export.
/// </summary>
public sealed partial class Texture2DView
{
    private readonly IRandomAccessSource _dataSource;
    private readonly long _dataOffset;
    private readonly long _dataLength;
    private readonly TextureDecodingOptions _decoding;

    private Texture2DView(Texture2DInfo info, IRandomAccessSource dataSource, long dataOffset, long dataLength,
        TextureDecodingOptions decoding)
    {
        Info = info;
        _dataSource = dataSource;
        _dataOffset = dataOffset;
        _dataLength = dataLength;
        _decoding = decoding;
    }

    public Texture2DInfo Info { get; }
    /// <summary>Plugin-owned private fields; Core consumers never inspect this bag.</summary>
    public AssetExtensionBag Extensions { get; } = new();

    public static Texture2DView Read(AssetEntry entry)
        => AssetReadDispatcher.Read(entry, () => ReadStandard(entry));

    public static Texture2DView ReadStandard(AssetEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        if (entry.ClassId != (int)ClassId.Texture2D)
        {
            throw new InvalidDataException($"Object {entry.PathId} is not a Texture2D.");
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

        // Texture. 2023.2 (and Unity 6000) dropped m_ForcedFallbackFormat/m_DownscaleFallback;
        // the TypeTree tells us whether they are present instead of guessing from the version string.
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

        // Texture2D
        var width = cursor.ReadInt32();
        var height = cursor.ReadInt32();
        var completeImageSize = cursor.ReadInt32();

        if (Field("m_MipsStripped", major >= 2020))
        {
            cursor.Skip(4); // m_MipsStripped
        }

        var format = (TextureFormat)cursor.ReadInt32();
        var mipCount = 1;
        if (major < 5 || (major == 5 && minor < 2))
        {
            var mipMap = cursor.ReadBoolean();
            mipCount = mipMap ? 0 : 1;
        }
        else
        {
            mipCount = cursor.ReadInt32();
        }

        var isReadable = true;
        if (major > 2 || (major == 2 && minor >= 6))
        {
            isReadable = cursor.ReadBoolean();
        }

        if ((entry.Hints.FindBool(TextureLayoutHints.HasIsPreProcessed) ?? (major >= 2020)))
        {
            cursor.Skip(1); // m_IsPreProcessed
        }

        if (Field("m_IgnoreMasterTextureLimit", major > 2019 || (major == 2019 && minor >= 3)) ||
            Field("m_IgnoreMipmapLimit", false))
        {
            cursor.Skip(1); // m_IgnoreMasterTextureLimit / m_IgnoreMipmapLimit
        }

        if (Field("m_MipmapLimitGroupName", major > 2022 || (major == 2022 && minor >= 2)))
        {
            cursor.Align(4);
            cursor.ReadAlignedString(); // m_MipmapLimitGroupName
        }

        if (entry.Hints.GetBool(TextureLayoutHints.AlignBeforeStreamingMipmaps))
        {
            cursor.Align(4);
        }

        if (Field("m_StreamingMipmaps", entry.Hints.FindBool(TextureLayoutHints.HasStreamingMipmaps) ??
            (major > 2018 || (major == 2018 && minor >= 2))))
        {
            cursor.Skip(1); // m_StreamingMipmaps
        }

        cursor.Align(4);

        if (Field("m_StreamingMipmapsPriority", entry.Hints.FindBool(TextureLayoutHints.HasStreamingMipmapsPriority) ??
            (major > 2018 || (major == 2018 && minor >= 2))))
        {
            cursor.Skip(4); // m_StreamingMipmapsPriority
        }

        if (entry.Hints.GetBool(TextureLayoutHints.HasIsCompressed))
        {
            cursor.Skip(1); // m_IsCompressed
            cursor.Align(4);
        }

        if (entry.Hints.GetBool(TextureLayoutHints.AlignBeforeImageCount))
        {
            cursor.Align(4);
        }

        cursor.Skip(4); // m_ImageCount
        cursor.Skip(4); // m_TextureDimension

        // GLTextureSettings
        var filterMode = cursor.ReadInt32();
        var anisotropicLevel = cursor.ReadInt32();
        var mipMapBias = cursor.ReadSingle();
        int wrapMode;
        if (major >= 2017)
        {
            wrapMode = cursor.ReadInt32(); // m_WrapU
            cursor.Skip(8); // m_WrapV / m_WrapW
        }
        else
        {
            wrapMode = cursor.ReadInt32();
        }

        if (Field("m_TextureGroup", entry.Hints.FindBool(TextureLayoutHints.HasTextureGroup) ?? false))
        {
            cursor.Skip(4); // m_TextureGroup
        }

        if (entry.Hints.GetBool(TextureLayoutHints.HasGlobalTrilinearSetting))
        {
            cursor.Skip(4); // m_UseGlobalTrilinearSetting
            cursor.Align(4);
        }

        if (major >= 3)
        {
            cursor.Skip(4); // m_LightmapFormat
        }

        if (major > 3 || (major == 3 && minor >= 5))
        {
            cursor.Skip(4); // m_ColorSpace
        }

        if (Field("m_PlatformBlob", major > 2020 || (major == 2020 && minor >= 2)))
        {
            var blobLength = cursor.ReadInt32();
            if (blobLength < 0)
            {
                throw new InvalidDataException($"Texture '{name}' has a negative m_PlatformBlob length {blobLength}.");
            }

            if (blobLength > cursor.Remaining)
            {
                throw new InvalidDataException(
                    $"Texture '{name}' m_PlatformBlob length {blobLength} exceeds the remaining {cursor.Remaining} bytes.");
            }

            cursor.Skip(blobLength);
            cursor.Align(4);
        }

        var imageDataSize = cursor.ReadInt32();
        string? streamPath = null;
        long streamOffset = 0;
        uint streamSize = 0;

        if (imageDataSize == 0 && (major > 5 || (major == 5 && minor >= 3)))
        {
            if (entry.Hints.GetBool(TextureLayoutHints.HasExternalMipRelativeIndex))
                cursor.Skip(4); // m_ExternalMipRelativeIndex
            streamOffset = (entry.Hints.FindBool(TextureLayoutHints.StreamingOffset64Bit) ?? major >= 2020)
                ? cursor.ReadInt64() : cursor.ReadUInt32();
            streamSize = cursor.ReadUInt32();
            streamPath = cursor.ReadAlignedString();
        }

        ValidateDimensions(width, height);

        var info = new Texture2DInfo(
            name,
            width,
            height,
            format,
            mipCount,
            isReadable,
            completeImageSize,
            imageDataSize,
            streamPath,
            streamOffset,
            streamSize,
            filterMode,
            anisotropicLevel,
            mipMapBias,
            wrapMode);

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
                    $"Texture '{name}' stream range 0x{streamOffset:X}+0x{streamSize:X} is outside '{streamPath}'.");
            }

            return new Texture2DView(info, external, streamOffset, streamSize, entry.File.TextureDecoding);
        }

        if (imageDataSize < 0 || imageDataSize > objectSource.Length - cursor.Position)
        {
            throw new InvalidDataException(
                $"Texture '{name}' inline data size {imageDataSize} exceeds object size {objectSource.Length}.");
        }

        return new Texture2DView(info, objectSource, cursor.Position, imageDataSize, entry.File.TextureDecoding);
    }

    /// <summary>Size in bytes of mip 0 for the current format and dimensions.</summary>
    public long GetMip0Size() => TextureFormatInfo.GetMip0Size(Info.Format, Info.Width, Info.Height);

    /// <summary>Decodes mip 0 to top-down RGBA32. The returned array is <c>Width * Height * 4</c>.</summary>
    public byte[] DecodeMip0()
    {
        EnsureDecodable();
        if (IsCrunch(Info.Format)) return DecodeCrunchMip0();

        var pixels = (long)Info.Width * Info.Height;

        var mip0Size = GetMip0Size();
        if (mip0Size < 0)
        {
            throw new NotSupportedException(
                $"Texture format {Info.Format} has no managed decoder; use Raw export to preserve the serialized texture data.");
        }

        if (_dataLength < mip0Size)
        {
            throw new InvalidDataException(
                $"Texture '{Info.Name}' has 0x{_dataLength:X} data bytes, needs 0x{mip0Size:X} for mip 0.");
        }

        var resultLength = ArrayCapacity.Length(checked(pixels * 4));
        var mip0 = new byte[ArrayCapacity.Length(mip0Size)];
        _dataSource.ReadExactly(_dataOffset, mip0);

        var result = new byte[resultLength];
        var useAssetRipper = _decoding.BcDecoder == BcDecoderBackend.AssetRipper;
        switch (Info.Format)
        {
            case TextureFormat.DXT1:
                if (useAssetRipper)
                    CompressedTextureDecoders.Decode(Info.Format, mip0, result, Info.Width, Info.Height);
                else
                    BcDecoders.Decode(mip0, result, Info.Width, Info.Height, CompressionFormat.Bc1WithAlpha);
                break;

            case TextureFormat.DXT5:
                if (useAssetRipper)
                    CompressedTextureDecoders.Decode(Info.Format, mip0, result, Info.Width, Info.Height);
                else
                    BcDecoders.Decode(mip0, result, Info.Width, Info.Height, CompressionFormat.Bc3);
                break;

            case TextureFormat.BC4:
                if (useAssetRipper)
                    CompressedTextureDecoders.Decode(Info.Format, mip0, result, Info.Width, Info.Height);
                else
                    BcDecoders.Decode(mip0, result, Info.Width, Info.Height, CompressionFormat.Bc4);
                break;

            case TextureFormat.BC5:
                if (useAssetRipper)
                    CompressedTextureDecoders.Decode(Info.Format, mip0, result, Info.Width, Info.Height);
                else
                    BcDecoders.Decode(mip0, result, Info.Width, Info.Height, CompressionFormat.Bc5);
                break;

            case TextureFormat.BC6H:
                BcDecoders.DecodeBc6h(mip0, result, Info.Width, Info.Height);
                break;

            case TextureFormat.BC7:
                if (useAssetRipper)
                    CompressedTextureDecoders.Decode(Info.Format, mip0, result, Info.Width, Info.Height);
                else
                    BcDecoders.Decode(mip0, result, Info.Width, Info.Height, CompressionFormat.Bc7);
                break;

            default:
                if (CompressedTextureDecoders.IsSupported(Info.Format))
                {
                    CompressedTextureDecoders.Decode(Info.Format, mip0, result, Info.Width, Info.Height);
                }
                else
                {
                    PixelDecoders.Decode(Info.Format, mip0, result, Info.Width, Info.Height);
                }

                break;
        }

        return result;
    }

    private byte[] DecodeCrunchMip0()
    {
        var baseFormat = CrunchBaseFormat(Info.Format);
        var dxt = DecodeCrunchDxt(0);
        var expected = TextureFormatInfo.GetMip0Size(baseFormat, Info.Width, Info.Height);
        if (expected < 0 || dxt.Length < expected)
        {
            throw new InvalidDataException(
                $"Crunched texture '{Info.Name}' decoded to {dxt.Length} bytes, expected at least {expected} for {baseFormat}.");
        }

        var result = new byte[ArrayCapacity.Length(checked((long)Info.Width * Info.Height * 4))];
        if (baseFormat == TextureFormat.DXT1)
        {
            BcDecoders.Decode(dxt, result, Info.Width, Info.Height, CompressionFormat.Bc1WithAlpha);
        }
        else if (baseFormat == TextureFormat.DXT5)
        {
            BcDecoders.Decode(dxt, result, Info.Width, Info.Height, CompressionFormat.Bc3);
        }
        else
        {
            CompressedTextureDecoders.Decode(baseFormat, dxt, result, Info.Width, Info.Height);
        }

        return result;
    }

    private byte[] DecodeCrunchDxt(int level)
    {
        var length = checked((int)_dataLength);
        var data = new byte[ArrayCapacity.Length(length)];
        _dataSource.ReadExactly(_dataOffset, data);
        try
        {
            if (Info.Format == TextureFormat.ETC_RGB4Crunched &&
                CrunchTexture.GetTextureInfo(data).Format != CrnFormat.Etc1)
            {
                throw new InvalidDataException(
                    $"Crunched ETC texture '{Info.Name}' does not contain ETC1 blocks.");
            }

            return CrunchTexture.DecodeUnityCrunch(data, level)
                ?? throw new InvalidDataException($"Crunched texture '{Info.Name}' returned no block data.");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            throw new InvalidDataException($"Crunched texture '{Info.Name}' could not be decoded: {ex.Message}", ex);
        }
    }

    internal static bool IsCrunch(TextureFormat format) =>
        format is TextureFormat.DXT1Crunched or TextureFormat.DXT5Crunched or TextureFormat.ETC_RGB4Crunched;

    internal static TextureFormat CrunchBaseFormat(TextureFormat format) => format switch
    {
        TextureFormat.DXT1Crunched => TextureFormat.DXT1,
        TextureFormat.DXT5Crunched => TextureFormat.DXT5,
        TextureFormat.ETC_RGB4Crunched => TextureFormat.ETC_RGB4,
        _ => throw new ArgumentOutOfRangeException(nameof(format), format, "Texture is not Crunched."),
    };

    /// <summary>Copies the raw mip 0 bytes without decoding.</summary>
    public void CopyRawMip0(Stream destination)
    {
        ArgumentNullException.ThrowIfNull(destination);
        EnsureDecodable();
        if (IsCrunch(Info.Format))
        {
            destination.Write(DecodeCrunchDxt(0));
            return;
        }

        var mip0Size = GetMip0Size();
        if (mip0Size < 0)
        {
            throw new NotSupportedException($"Texture format {Info.Format} has unknown mip 0 size.");
        }

        var buffer = new byte[Math.Min(mip0Size, 1 << 16)];
        var copied = 0L;
        while (copied < mip0Size)
        {
            var count = (int)Math.Min(buffer.Length, mip0Size - copied);
            _dataSource.ReadExactly(_dataOffset + copied, buffer.AsSpan(0, count));
            destination.Write(buffer, 0, count);
            copied += count;
        }
    }

    public void ExportPng(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        var rgba = DecodeMip0();
        var directory = Path.GetDirectoryName(Path.GetFullPath(path));
        if (directory is not null)
        {
            Directory.CreateDirectory(directory);
        }

        PngWriter.Write(path, rgba, Info.Width, Info.Height);
    }

    /// <summary>True when this standalone texture should be preserved as Radiance .hdr.</summary>
    public bool ExportsHdr => _decoding.PreserveHdrTextures &&
        CompressedTextureDecoders.IsHdrExportFormat(Info.Format);

    /// <summary>Extension matching <see cref="ExportsHdr"/>.</summary>
    public string ExportExtension => ExportsHdr ? ".hdr" : ".png";

    /// <summary>Exports as PNG, or as Radiance .hdr when HDR preservation is enabled.</summary>
    public void ExportImage(string path)
    {
        if (!ExportsHdr)
        {
            ExportPng(path);
            return;
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        EnsureDecodable();
        var mip0Size = GetMip0Size();
        if (mip0Size < 0)
        {
            throw new NotSupportedException($"Texture format {Info.Format} has no HDR decoder.");
        }

        if (_dataLength < mip0Size)
        {
            throw new InvalidDataException(
                $"Texture '{Info.Name}' has 0x{_dataLength:X} data bytes, needs 0x{mip0Size:X} for mip 0.");
        }

        var mip0 = new byte[ArrayCapacity.Length(mip0Size)];
        _dataSource.ReadExactly(_dataOffset, mip0);
        var rgba = new float[ArrayCapacity.Length(checked((long)Info.Width * Info.Height * 4))];
        CompressedTextureDecoders.DecodeHdr(Info.Format, mip0, rgba, Info.Width, Info.Height);
        var directory = Path.GetDirectoryName(Path.GetFullPath(path));
        if (directory is not null)
        {
            Directory.CreateDirectory(directory);
        }

        HdrWriter.Write(path, rgba, Info.Width, Info.Height);
    }

    private static void ValidateDimensions(int width, int height)
    {
        if (width < 0 || height < 0)
        {
            throw new InvalidDataException($"Texture dimensions {width}x{height} are invalid.");
        }

    }

    /// <summary>
    /// A 0x0 texture is a runtime placeholder (for example a font atlas that is generated on
    /// demand), not corruption: it parses fine but has nothing to decode.
    /// </summary>
    private void EnsureDecodable()
    {
        if (Info.Width <= 0 || Info.Height <= 0)
        {
            throw new EmptyAssetException(
                $"Texture '{Info.Name}' has no pixels ({Info.Width}x{Info.Height}).");
        }
    }
}
