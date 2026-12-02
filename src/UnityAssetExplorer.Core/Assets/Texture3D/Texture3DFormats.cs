using System.Collections.Frozen;
using UnityAssetExplorer.Core.Assets.Texture2D;

namespace UnityAssetExplorer.Core.Assets.Texture3D;

/// <summary>
/// Unity's native <c>GraphicsFormat</c> values. Serialized <c>Texture3D.m_Format</c> stores this
/// enum, not <see cref="TextureFormat"/>; the values are the ones in Unity's
/// <c>Runtime/Graphics/Format.h</c> (which contains a few values that the public C# enum omits).
/// </summary>
public enum Texture3DGraphicsFormat
{
    R8Srgb = 1,
    R8G8Srgb = 2,
    R8G8B8Srgb = 3,
    R8G8B8A8Srgb = 4,
    R8Unorm = 5,
    R8G8Unorm = 6,
    R8G8B8Unorm = 7,
    R8G8B8A8Unorm = 8,
    R8Snorm = 9,
    R8G8Snorm = 10,
    R8G8B8Snorm = 11,
    R8G8B8A8Snorm = 12,
    R16Unorm = 21,
    R16G16Unorm = 22,
    R16G16B16Unorm = 23,
    R16G16B16A16Unorm = 24,
    R16Snorm = 25,
    R16G16Snorm = 26,
    R16G16B16Snorm = 27,
    R16G16B16A16Snorm = 28,
    R16Sfloat = 45,
    R16G16Sfloat = 46,
    R16G16B16Sfloat = 47,
    R16G16B16A16Sfloat = 48,
    R32Sfloat = 49,
    R32G32Sfloat = 50,
    R32G32B32Sfloat = 51,
    R32G32B32A32Sfloat = 52,
    L8Unorm = 53,
    A8Unorm = 54,
    A16Unorm = 55,
    B8G8R8Srgb = 56,
    B8G8R8A8Srgb = 57,
    B8G8R8Unorm = 58,
    B8G8R8A8Unorm = 59,
    R4G4B4A4UnormPack16 = 66,
    B4G4R4A4UnormPack16 = 67,
    R5G6B5UnormPack16 = 68,
    B5G6R5UnormPack16 = 69,
    R5G5B5A1UnormPack16 = 70,
    B5G5R5A1UnormPack16 = 71,
    A1R5G5B5UnormPack16 = 72,
    E5B9G9R9UfloatPack32 = 73,
    A8R8G8B8Srgb = 87,
    A8R8G8B8Unorm = 88,

    // Block-compressed family (16-byte blocks unless noted). The volume reader decodes these to
    // RGBA32 for preview/export because a compressed volume cannot be row-flipped losslessly.
    Bc1Srgb = 96,
    Bc1Unorm = 97,
    Bc3Srgb = 100,
    Bc3Unorm = 101,
    Bc4Unorm = 102,
    Bc5Unorm = 104,
    Bc7Srgb = 108,
    Bc7Unorm = 109,
    PvrtcRgb2Srgb = 110,
    PvrtcRgb2Unorm = 111,
    PvrtcRgb4Srgb = 112,
    PvrtcRgb4Unorm = 113,
    PvrtcRgba2Srgb = 114,
    PvrtcRgba2Unorm = 115,
    PvrtcRgba4Srgb = 116,
    PvrtcRgba4Unorm = 117,
    EtcRgbUnorm = 118,
    Etc2RgbSrgb = 119,
    Etc2RgbUnorm = 120,
    Etc2RgbA1Srgb = 121,
    Etc2RgbA1Unorm = 122,
    Etc2RgbaSrgb = 123,
    Etc2RgbaUnorm = 124,
    EacRUnorm = 125,
    EacRSnorm = 126,
    EacRgUnorm = 127,
    EacRgSnorm = 128,
    Astc4x4Srgb = 129,
    Astc4x4Unorm = 130,
    Astc5x5Srgb = 131,
    Astc5x5Unorm = 132,
    Astc6x6Srgb = 133,
    Astc6x6Unorm = 134,
    Astc8x8Srgb = 135,
    Astc8x8Unorm = 136,
    Astc10x10Srgb = 137,
    Astc10x10Unorm = 138,
    Astc12x12Srgb = 139,
    Astc12x12Unorm = 140,
}

/// <summary>Channel sample type used by the KTX2 data-format descriptor.</summary>
public enum Texture3DSampleType
{
    Unorm,
    Snorm,
    UInt,
    SInt,
    Float,
    UFloat,
}

/// <summary>One DFD sample: channel id 0..2 = R/G/B, 3 = A, bit offset from the least significant bit.</summary>
public readonly record struct Texture3DChannelSample(
    byte Channel,
    byte BitOffset,
    byte BitLength,
    Texture3DSampleType Type);

/// <summary>Legacy DDS pixel masks for formats that have no DXGI equivalent (24-bit and packed 16-bit).</summary>
public readonly record struct DdsLegacyPixelFormat(uint BitCount, uint RMask, uint GMask, uint BMask, uint AMask);

/// <summary>Pixel layouts that have no direct <see cref="TextureFormat"/> decoder.</summary>
public enum Texture3DPackedKind
{
    None = 0,
    Bgr24,
    Argb32,
    B4G4R4A4,
    B5G6R5,
    R5G5B5A1,
    B5G5R5A1,
    A1R5G5B5,
}

/// <summary>
/// Everything the volume reader, preview and DDS/KTX2 writers need for one serialized
/// <c>m_Format</c> value. The table is deliberately explicit: Texture3D stores a GraphicsFormat,
/// and guessing its byte layout from the TextureFormat enum produces wrong bytes.
/// </summary>
public sealed record Texture3DFormatInfo(
    Texture3DGraphicsFormat Format,
    int BytesPerPixel,
    IReadOnlyList<Texture3DChannelSample> Samples,
    TextureFormat? Decoder,
    Texture3DPackedKind Packed,
    int DxgiFormat,
    DdsLegacyPixelFormat? Legacy,
    uint VkFormat,
    int TypeSize,
    bool PadToFourChannels,
    uint PadValue,
    bool IsSrgb)
{
    public string Name => Format.ToString();

    /// <summary>
    /// True when the pixel payload is block-compressed and must be decoded before rows can be
    /// reordered; <see cref="BytesPerPixel"/> is 0 for these entries.
    /// </summary>
    public bool IsBlockCompressed => Decoder is { } decoder &&
        CompressedTextureDecoders.IsSupported(decoder);
}

public static class Texture3DFormats
{
    private const uint DdsRgb24MasksR = 0x0000FF;
    private const uint DdsRgb24MasksG = 0x00FF00;
    private const uint DdsRgb24MasksB = 0xFF0000;

    private static readonly FrozenDictionary<int, Texture3DFormatInfo> Entries = Build();

    public static bool TryGet(int value, out Texture3DFormatInfo info)
        => Entries.TryGetValue(value, out info!);

    /// <summary>Returns the layout or throws with the numeric value; unknown formats are not guessed.</summary>
    public static Texture3DFormatInfo Get(int value)
        => Entries.TryGetValue(value, out var info)
            ? info
            : throw new NotSupportedException(
                $"Texture3D GraphicsFormat {value} has no volume reader. Use Raw export to preserve the serialized pixels.");

    private static FrozenDictionary<int, Texture3DFormatInfo> Build()
    {
        var entries = new Dictionary<int, Texture3DFormatInfo>();
        void Add(Texture3DFormatInfo info) => entries.Add((int)info.Format, info);

        // --- 8-bit unorm/snorm (R, RG, RGB, RGBA; RGB/BGR order follows the format name) ---
        Add(Unpacked(Texture3DGraphicsFormat.R8Unorm, 1, TextureFormat.R8, 61, 9,
            samples: Packed8(Texture3DSampleType.Unorm, 0)));
        Add(Unpacked(Texture3DGraphicsFormat.R8Srgb, 1, TextureFormat.R8, 61, 15,
            samples: Packed8(Texture3DSampleType.Unorm, 0), srgb: true));
        Add(Unpacked(Texture3DGraphicsFormat.R8Snorm, 1, TextureFormat.R8_SIGNED, 63, 10,
            samples: Packed8(Texture3DSampleType.Snorm, 0)));

        Add(Unpacked(Texture3DGraphicsFormat.R8G8Unorm, 2, TextureFormat.RG16, 49, 16,
            samples: Packed8(Texture3DSampleType.Unorm, 0, 1)));
        Add(Unpacked(Texture3DGraphicsFormat.R8G8Srgb, 2, TextureFormat.RG16, 49, 22,
            samples: Packed8(Texture3DSampleType.Unorm, 0, 1), srgb: true));
        Add(Unpacked(Texture3DGraphicsFormat.R8G8Snorm, 2, TextureFormat.RG16_SIGNED, 51, 17,
            samples: Packed8(Texture3DSampleType.Snorm, 0, 1)));

        Add(Unpacked(Texture3DGraphicsFormat.R8G8B8Unorm, 3, TextureFormat.RGB24, -1, 23,
            samples: Packed8(Texture3DSampleType.Unorm, 0, 1, 2),
            legacy: new DdsLegacyPixelFormat(24, DdsRgb24MasksR, DdsRgb24MasksG, DdsRgb24MasksB, 0)));
        Add(Unpacked(Texture3DGraphicsFormat.R8G8B8Srgb, 3, TextureFormat.RGB24, -1, 29,
            samples: Packed8(Texture3DSampleType.Unorm, 0, 1, 2),
            legacy: new DdsLegacyPixelFormat(24, DdsRgb24MasksR, DdsRgb24MasksG, DdsRgb24MasksB, 0),
            srgb: true));
        Add(Unpacked(Texture3DGraphicsFormat.R8G8B8Snorm, 3, TextureFormat.RGB24_SIGNED, 31, 24,
            samples: Packed8(Texture3DSampleType.Snorm, 0, 1, 2), padToFour: true, padValue: 0x7F));

        Add(Unpacked(Texture3DGraphicsFormat.R8G8B8A8Unorm, 4, TextureFormat.RGBA32, 28, 37,
            samples: Packed8(Texture3DSampleType.Unorm, 0, 1, 2, 3)));
        Add(Unpacked(Texture3DGraphicsFormat.R8G8B8A8Srgb, 4, TextureFormat.RGBA32, 29, 43,
            samples: Packed8(Texture3DSampleType.Unorm, 0, 1, 2, 3), srgb: true));
        Add(Unpacked(Texture3DGraphicsFormat.R8G8B8A8Snorm, 4, TextureFormat.RGBA32_SIGNED, 31, 38,
            samples: Packed8(Texture3DSampleType.Snorm, 0, 1, 2, 3)));

        Add(Unpacked(Texture3DGraphicsFormat.B8G8R8Unorm, 3, null, -1, 30,
            samples: Packed8(Texture3DSampleType.Unorm, 2, 1, 0),
            legacy: new DdsLegacyPixelFormat(24, 0xFF0000, 0x00FF00, 0x0000FF, 0),
            packed: Texture3DPackedKind.Bgr24));
        Add(Unpacked(Texture3DGraphicsFormat.B8G8R8Srgb, 3, null, -1, 36,
            samples: Packed8(Texture3DSampleType.Unorm, 2, 1, 0),
            legacy: new DdsLegacyPixelFormat(24, 0xFF0000, 0x00FF00, 0x0000FF, 0),
            packed: Texture3DPackedKind.Bgr24, srgb: true));
        Add(Unpacked(Texture3DGraphicsFormat.B8G8R8A8Unorm, 4, TextureFormat.BGRA32, 87, 44,
            samples: Packed8(Texture3DSampleType.Unorm, 2, 1, 0, 3)));
        Add(Unpacked(Texture3DGraphicsFormat.B8G8R8A8Srgb, 4, TextureFormat.BGRA32, 91, 50,
            samples: Packed8(Texture3DSampleType.Unorm, 2, 1, 0, 3), srgb: true));

        Add(Unpacked(Texture3DGraphicsFormat.A8R8G8B8Unorm, 4, TextureFormat.ARGB32, 28, 0,
            samples: Packed8(Texture3DSampleType.Unorm, 3, 0, 1, 2),
            packed: Texture3DPackedKind.Argb32));
        Add(Unpacked(Texture3DGraphicsFormat.A8R8G8B8Srgb, 4, TextureFormat.ARGB32, 29, 0,
            samples: Packed8(Texture3DSampleType.Unorm, 3, 0, 1, 2),
            packed: Texture3DPackedKind.Argb32, srgb: true));

        // --- single-channel alpha/luminance ---
        Add(Unpacked(Texture3DGraphicsFormat.L8Unorm, 1, TextureFormat.R8, 61, 0,
            samples: Packed8(Texture3DSampleType.Unorm, 0)));
        Add(Unpacked(Texture3DGraphicsFormat.A8Unorm, 1, TextureFormat.Alpha8, 65, 0,
            samples: Packed8(Texture3DSampleType.Unorm, 3)));
        Add(Unpacked(Texture3DGraphicsFormat.A16Unorm, 2, TextureFormat.R16, 56, 0,
            samples: Packed16(Texture3DSampleType.Unorm, 3), typeSize: 2));

        // --- 16-bit unorm/snorm/float ---
        Add(Unpacked(Texture3DGraphicsFormat.R16Unorm, 2, TextureFormat.R16, 56, 70,
            samples: Packed16(Texture3DSampleType.Unorm, 0), typeSize: 2));
        Add(Unpacked(Texture3DGraphicsFormat.R16Snorm, 2, TextureFormat.R16_SIGNED, 58, 71,
            samples: Packed16(Texture3DSampleType.Snorm, 0), typeSize: 2));
        Add(Unpacked(Texture3DGraphicsFormat.R16Sfloat, 2, TextureFormat.RHalf, 54, 76,
            samples: Packed16(Texture3DSampleType.Float, 0), typeSize: 2));
        Add(Unpacked(Texture3DGraphicsFormat.R16G16Unorm, 4, TextureFormat.RG32, 35, 77,
            samples: Packed16(Texture3DSampleType.Unorm, 0, 1), typeSize: 2));
        Add(Unpacked(Texture3DGraphicsFormat.R16G16Snorm, 4, TextureFormat.RG32_SIGNED, 37, 78,
            samples: Packed16(Texture3DSampleType.Snorm, 0, 1), typeSize: 2));
        Add(Unpacked(Texture3DGraphicsFormat.R16G16Sfloat, 4, TextureFormat.RGHalf, 34, 83,
            samples: Packed16(Texture3DSampleType.Float, 0, 1), typeSize: 2));
        Add(Unpacked(Texture3DGraphicsFormat.R16G16B16Unorm, 6, TextureFormat.RGB48, 11, 84,
            samples: Packed16(Texture3DSampleType.Unorm, 0, 1, 2), typeSize: 2, padToFour: true, padValue: 0xFFFF));
        Add(Unpacked(Texture3DGraphicsFormat.R16G16B16Snorm, 6, TextureFormat.RGB48_SIGNED, 13, 85,
            samples: Packed16(Texture3DSampleType.Snorm, 0, 1, 2), typeSize: 2, padToFour: true, padValue: 0x7FFF));
        Add(Unpacked(Texture3DGraphicsFormat.R16G16B16Sfloat, 6, null, 10, 90,
            samples: Packed16(Texture3DSampleType.Float, 0, 1, 2), typeSize: 2, padToFour: true, padValue: 0x3C00));
        Add(Unpacked(Texture3DGraphicsFormat.R16G16B16A16Unorm, 8, TextureFormat.RGBA64, 11, 91,
            samples: Packed16(Texture3DSampleType.Unorm, 0, 1, 2, 3), typeSize: 2));
        Add(Unpacked(Texture3DGraphicsFormat.R16G16B16A16Snorm, 8, TextureFormat.RGBA64_SIGNED, 13, 92,
            samples: Packed16(Texture3DSampleType.Snorm, 0, 1, 2, 3), typeSize: 2));
        Add(Unpacked(Texture3DGraphicsFormat.R16G16B16A16Sfloat, 8, TextureFormat.RGBAHalf, 10, 97,
            samples: Packed16(Texture3DSampleType.Float, 0, 1, 2, 3), typeSize: 2));

        // --- 32-bit float ---
        Add(Unpacked(Texture3DGraphicsFormat.R32Sfloat, 4, TextureFormat.RFloat, 41, 100,
            samples: Packed32(Texture3DSampleType.Float, 0), typeSize: 4));
        Add(Unpacked(Texture3DGraphicsFormat.R32G32Sfloat, 8, TextureFormat.RGFloat, 16, 103,
            samples: Packed32(Texture3DSampleType.Float, 0, 1), typeSize: 4));
        Add(Unpacked(Texture3DGraphicsFormat.R32G32B32Sfloat, 12, null, 2, 106,
            samples: Packed32(Texture3DSampleType.Float, 0, 1, 2), typeSize: 4, padToFour: true, padValue: 0x3F800000));
        Add(Unpacked(Texture3DGraphicsFormat.R32G32B32A32Sfloat, 16, TextureFormat.RGBAFloat, 2, 109,
            samples: Packed32(Texture3DSampleType.Float, 0, 1, 2, 3), typeSize: 4));

        // --- packed 16-bit ---
        Add(Unpacked(Texture3DGraphicsFormat.R4G4B4A4UnormPack16, 2, TextureFormat.RGBA4444, -1, 2,
            samples: Packed(Texture3DSampleType.Unorm, (0, 12, 4), (1, 8, 4), (2, 4, 4), (3, 0, 4)),
            legacy: new DdsLegacyPixelFormat(16, 0xF000, 0x0F00, 0x00F0, 0x000F), typeSize: 2));
        Add(Unpacked(Texture3DGraphicsFormat.B4G4R4A4UnormPack16, 2, null, -1, 3,
            samples: Packed(Texture3DSampleType.Unorm, (2, 12, 4), (1, 8, 4), (0, 4, 4), (3, 0, 4)),
            legacy: new DdsLegacyPixelFormat(16, 0x00F0, 0x0F00, 0xF000, 0x000F),
            packed: Texture3DPackedKind.B4G4R4A4, typeSize: 2));
        Add(Unpacked(Texture3DGraphicsFormat.R5G6B5UnormPack16, 2, TextureFormat.RGB565, -1, 4,
            samples: Packed(Texture3DSampleType.Unorm, (0, 11, 5), (1, 5, 6), (2, 0, 5)),
            legacy: new DdsLegacyPixelFormat(16, 0xF800, 0x07E0, 0x001F, 0), typeSize: 2));
        Add(Unpacked(Texture3DGraphicsFormat.B5G6R5UnormPack16, 2, null, -1, 5,
            samples: Packed(Texture3DSampleType.Unorm, (2, 11, 5), (1, 5, 6), (0, 0, 5)),
            legacy: new DdsLegacyPixelFormat(16, 0x001F, 0x07E0, 0xF800, 0),
            packed: Texture3DPackedKind.B5G6R5, typeSize: 2));
        Add(Unpacked(Texture3DGraphicsFormat.R5G5B5A1UnormPack16, 2, null, -1, 6,
            samples: Packed(Texture3DSampleType.Unorm, (0, 11, 5), (1, 6, 5), (2, 1, 5), (3, 0, 1)),
            legacy: new DdsLegacyPixelFormat(16, 0xF800, 0x07C0, 0x003E, 0x0001),
            packed: Texture3DPackedKind.R5G5B5A1, typeSize: 2));
        Add(Unpacked(Texture3DGraphicsFormat.B5G5R5A1UnormPack16, 2, null, -1, 7,
            samples: Packed(Texture3DSampleType.Unorm, (2, 11, 5), (1, 6, 5), (0, 1, 5), (3, 0, 1)),
            legacy: new DdsLegacyPixelFormat(16, 0x003E, 0x07C0, 0xF800, 0x0001),
            packed: Texture3DPackedKind.B5G5R5A1, typeSize: 2));
        Add(Unpacked(Texture3DGraphicsFormat.A1R5G5B5UnormPack16, 2, null, -1, 8,
            samples: Packed(Texture3DSampleType.Unorm, (3, 15, 1), (0, 10, 5), (1, 5, 5), (2, 0, 5)),
            legacy: new DdsLegacyPixelFormat(16, 0x7C00, 0x03E0, 0x001F, 0x8000),
            packed: Texture3DPackedKind.A1R5G5B5, typeSize: 2));

        // --- shared-exponent float ---
        Add(Unpacked(Texture3DGraphicsFormat.E5B9G9R9UfloatPack32, 4, TextureFormat.RGB9e5Float, 67, 123,
            samples: Rgb9e5Samples(), typeSize: 4));

        // --- block-compressed families ---
        // A compressed volume cannot be row-flipped without re-encoding, so these entries decode
        // to top-down RGBA32 and the exporters write that RGBA8 volume. BC6H/BC4-SNorm/BC5-SNorm
        // and ASTC HDR need float or signed block decoding, which the volume path does not have.
        Add(Blocked(Texture3DGraphicsFormat.Bc1Srgb, TextureFormat.DXT1, srgb: true));
        Add(Blocked(Texture3DGraphicsFormat.Bc1Unorm, TextureFormat.DXT1));
        Add(Blocked(Texture3DGraphicsFormat.Bc3Srgb, TextureFormat.DXT5, srgb: true));
        Add(Blocked(Texture3DGraphicsFormat.Bc3Unorm, TextureFormat.DXT5));
        Add(Blocked(Texture3DGraphicsFormat.Bc4Unorm, TextureFormat.BC4));
        Add(Blocked(Texture3DGraphicsFormat.Bc5Unorm, TextureFormat.BC5));
        Add(Blocked(Texture3DGraphicsFormat.Bc7Srgb, TextureFormat.BC7, srgb: true));
        Add(Blocked(Texture3DGraphicsFormat.Bc7Unorm, TextureFormat.BC7));
        Add(Blocked(Texture3DGraphicsFormat.PvrtcRgb2Srgb, TextureFormat.PVRTC_RGB2, srgb: true));
        Add(Blocked(Texture3DGraphicsFormat.PvrtcRgb2Unorm, TextureFormat.PVRTC_RGB2));
        Add(Blocked(Texture3DGraphicsFormat.PvrtcRgb4Srgb, TextureFormat.PVRTC_RGB4, srgb: true));
        Add(Blocked(Texture3DGraphicsFormat.PvrtcRgb4Unorm, TextureFormat.PVRTC_RGB4));
        Add(Blocked(Texture3DGraphicsFormat.PvrtcRgba2Srgb, TextureFormat.PVRTC_RGBA2, srgb: true));
        Add(Blocked(Texture3DGraphicsFormat.PvrtcRgba2Unorm, TextureFormat.PVRTC_RGBA2));
        Add(Blocked(Texture3DGraphicsFormat.PvrtcRgba4Srgb, TextureFormat.PVRTC_RGBA4, srgb: true));
        Add(Blocked(Texture3DGraphicsFormat.PvrtcRgba4Unorm, TextureFormat.PVRTC_RGBA4));
        Add(Blocked(Texture3DGraphicsFormat.EtcRgbUnorm, TextureFormat.ETC_RGB4));
        Add(Blocked(Texture3DGraphicsFormat.Etc2RgbSrgb, TextureFormat.ETC2_RGB, srgb: true));
        Add(Blocked(Texture3DGraphicsFormat.Etc2RgbUnorm, TextureFormat.ETC2_RGB));
        Add(Blocked(Texture3DGraphicsFormat.Etc2RgbA1Srgb, TextureFormat.ETC2_RGBA1, srgb: true));
        Add(Blocked(Texture3DGraphicsFormat.Etc2RgbA1Unorm, TextureFormat.ETC2_RGBA1));
        Add(Blocked(Texture3DGraphicsFormat.Etc2RgbaSrgb, TextureFormat.ETC2_RGBA8, srgb: true));
        Add(Blocked(Texture3DGraphicsFormat.Etc2RgbaUnorm, TextureFormat.ETC2_RGBA8));
        Add(Blocked(Texture3DGraphicsFormat.EacRUnorm, TextureFormat.EAC_R));
        Add(Blocked(Texture3DGraphicsFormat.EacRSnorm, TextureFormat.EAC_R_SIGNED));
        Add(Blocked(Texture3DGraphicsFormat.EacRgUnorm, TextureFormat.EAC_RG));
        Add(Blocked(Texture3DGraphicsFormat.EacRgSnorm, TextureFormat.EAC_RG_SIGNED));
        Add(Blocked(Texture3DGraphicsFormat.Astc4x4Srgb, TextureFormat.ASTC_4x4, srgb: true));
        Add(Blocked(Texture3DGraphicsFormat.Astc4x4Unorm, TextureFormat.ASTC_4x4));
        Add(Blocked(Texture3DGraphicsFormat.Astc5x5Srgb, TextureFormat.ASTC_5x5, srgb: true));
        Add(Blocked(Texture3DGraphicsFormat.Astc5x5Unorm, TextureFormat.ASTC_5x5));
        Add(Blocked(Texture3DGraphicsFormat.Astc6x6Srgb, TextureFormat.ASTC_6x6, srgb: true));
        Add(Blocked(Texture3DGraphicsFormat.Astc6x6Unorm, TextureFormat.ASTC_6x6));
        Add(Blocked(Texture3DGraphicsFormat.Astc8x8Srgb, TextureFormat.ASTC_8x8, srgb: true));
        Add(Blocked(Texture3DGraphicsFormat.Astc8x8Unorm, TextureFormat.ASTC_8x8));
        Add(Blocked(Texture3DGraphicsFormat.Astc10x10Srgb, TextureFormat.ASTC_10x10, srgb: true));
        Add(Blocked(Texture3DGraphicsFormat.Astc10x10Unorm, TextureFormat.ASTC_10x10));
        Add(Blocked(Texture3DGraphicsFormat.Astc12x12Srgb, TextureFormat.ASTC_12x12, srgb: true));
        Add(Blocked(Texture3DGraphicsFormat.Astc12x12Unorm, TextureFormat.ASTC_12x12));

        return entries.ToFrozenDictionary();
    }

    /// <summary>
    /// A block-compressed entry: no per-pixel byte size, no DDS masks/Vulkan format of its own
    /// (the exporters write the decoded RGBA8 volume), and a decoder used for whole slices.
    /// </summary>
    private static Texture3DFormatInfo Blocked(Texture3DGraphicsFormat format, TextureFormat decoder,
        bool srgb = false)
        => new(format, 0, [], decoder, Texture3DPackedKind.None, -1, null, 0, 1, false, 0, srgb);

    private static Texture3DFormatInfo Unpacked(
        Texture3DGraphicsFormat format,
        int bytesPerPixel,
        TextureFormat? decoder,
        int dxgi,
        uint vk,
        IReadOnlyList<Texture3DChannelSample> samples,
        DdsLegacyPixelFormat? legacy = null,
        Texture3DPackedKind packed = Texture3DPackedKind.None,
        int typeSize = 1,
        bool padToFour = false,
        uint padValue = 0,
        bool srgb = false)
        => new(format, bytesPerPixel, samples, decoder, packed, dxgi, legacy, vk, typeSize, padToFour, padValue, srgb);

    private static Texture3DChannelSample[] Packed8(Texture3DSampleType type, params byte[] channels)
        => Packed(type, [.. channels.Select((channel, index) => (channel, index * 8, 8))]);

    private static Texture3DChannelSample[] Packed16(Texture3DSampleType type, params byte[] channels)
        => Packed(type, [.. channels.Select((channel, index) => (channel, index * 16, 16))]);

    private static Texture3DChannelSample[] Packed32(Texture3DSampleType type, params byte[] channels)
        => Packed(type, [.. channels.Select((channel, index) => (channel, index * 32, 32))]);

    private static Texture3DChannelSample[] Packed(Texture3DSampleType type,
        params (byte Channel, int BitOffset, int BitLength)[] samples)
        => [.. samples.Select(sample => new Texture3DChannelSample(
            sample.Channel, (byte)sample.BitOffset, (byte)sample.BitLength, type))];

    /// <summary>E5B9G9R9 is stored as three 9-bit mantissas sharing one 5-bit exponent.</summary>
    private static Texture3DChannelSample[] Rgb9e5Samples()
        =>
        [
            new(0, 0, 9, Texture3DSampleType.Unorm),
            new(0, 27, 5, Texture3DSampleType.Unorm),
            new(1, 9, 9, Texture3DSampleType.Unorm),
            new(1, 27, 5, Texture3DSampleType.Unorm),
            new(2, 18, 9, Texture3DSampleType.Unorm),
            new(2, 27, 5, Texture3DSampleType.Unorm),
        ];
}
