namespace UnityAssetExplorer.Core.Assets.Texture2D;

/// <summary>Mip-0 byte sizes for the formats the explorer understands.</summary>
public static class TextureFormatInfo
{
    public static long GetMip0Size(TextureFormat format, int width, int height)
    {
        var pixels = (long)width * height;
        var blocks = BlockCount(width, height, 4, 4);

        return format switch
        {
            TextureFormat.Alpha8 or TextureFormat.R8 or TextureFormat.R8_SIGNED => pixels,
            TextureFormat.ARGB4444 or TextureFormat.RGB565 or TextureFormat.RGBA4444 or
                TextureFormat.R16 or TextureFormat.R16_SIGNED or TextureFormat.RHalf or
                TextureFormat.RG16 or TextureFormat.RG16_SIGNED or TextureFormat.YUY2 => pixels * 2,
            TextureFormat.RGB24 or TextureFormat.RGB24_SIGNED => pixels * 3,
            TextureFormat.RGBA32 or TextureFormat.ARGB32 or TextureFormat.BGRA32 or
                TextureFormat.RG32 or TextureFormat.RGBA32_SIGNED or TextureFormat.RFloat or
                TextureFormat.RGB9e5Float or TextureFormat.RGHalf => pixels * 4,
            TextureFormat.RGB48 or TextureFormat.RGB48_SIGNED => pixels * 6,
            TextureFormat.RGBAHalf or TextureFormat.RGFloat or TextureFormat.RGBA64 or
                TextureFormat.RGBA64_SIGNED => pixels * 8,
            TextureFormat.RGBAFloat => pixels * 16,
            TextureFormat.DXT1 or TextureFormat.BC4 or TextureFormat.ATC_RGB4 or
                TextureFormat.ETC_RGB4 or TextureFormat.ETC_RGB4_3DS or
                TextureFormat.ETC2_RGB or TextureFormat.ETC2_RGBA1 or
                TextureFormat.EAC_R or TextureFormat.EAC_R_SIGNED => blocks * 8,
            TextureFormat.DXT5 or TextureFormat.BC5 or TextureFormat.BC7 or TextureFormat.BC6H or
                TextureFormat.ATC_RGBA8 or TextureFormat.ETC2_RGBA8 or
                TextureFormat.ETC_RGBA8_3DS or TextureFormat.EAC_RG or
                TextureFormat.EAC_RG_SIGNED => blocks * 16,
            TextureFormat.PVRTC_RGB2 or TextureFormat.PVRTC_RGBA2 =>
                ((Math.Max(width, 16L) * Math.Max(height, 8L) * 2) + 7) / 8,
            TextureFormat.PVRTC_RGB4 or TextureFormat.PVRTC_RGBA4 =>
                ((Math.Max(width, 8L) * Math.Max(height, 8L) * 4) + 7) / 8,
            TextureFormat.ASTC_4x4 or TextureFormat.ASTC_RGBA_4x4 or TextureFormat.ASTC_HDR_4x4 =>
                BlockCount(width, height, 4, 4) * 16,
            TextureFormat.ASTC_5x5 or TextureFormat.ASTC_RGBA_5x5 or TextureFormat.ASTC_HDR_5x5 =>
                BlockCount(width, height, 5, 5) * 16,
            TextureFormat.ASTC_6x6 or TextureFormat.ASTC_RGBA_6x6 or TextureFormat.ASTC_HDR_6x6 =>
                BlockCount(width, height, 6, 6) * 16,
            TextureFormat.ASTC_8x8 or TextureFormat.ASTC_RGBA_8x8 or TextureFormat.ASTC_HDR_8x8 =>
                BlockCount(width, height, 8, 8) * 16,
            TextureFormat.ASTC_10x10 or TextureFormat.ASTC_RGBA_10x10 or TextureFormat.ASTC_HDR_10x10 =>
                BlockCount(width, height, 10, 10) * 16,
            TextureFormat.ASTC_12x12 or TextureFormat.ASTC_RGBA_12x12 or TextureFormat.ASTC_HDR_12x12 =>
                BlockCount(width, height, 12, 12) * 16,
            _ => -1,
        };
    }

    private static long BlockCount(int width, int height, int blockWidth, int blockHeight)
        => Math.Max(1, (width + (long)blockWidth - 1) / blockWidth) *
           Math.Max(1, (height + (long)blockHeight - 1) / blockHeight);
}
