using UnityAssetExplorer.Core.Assets.Common;
using UnityAssetExplorer.Core.Assets.Texture2D;
using UnityAssetExplorer.Core.Preview;
using UnityAssetExplorer.Core.Session;

namespace UnityAssetExplorer.Core.Assets.Font;

public sealed class FontPreview : IAssetPreviewProvider
{
    public int ClassId => (int)Formats.SerializedFile.ClassId.Font;

    public AssetPreview Create(AssetPreviewContext context, AssetEntry entry)
    {
        var font = FontView.Read(entry, context.CancellationToken);
        if (font.HasEmbeddedData)
        {
            // The host copies the payload once, straight into its own buffer: no MemoryStream and no
            // ToArray() copy on the preview path.
            return AssetPreview.FontPreview(new FontPreviewData(font), font.Name,
                $"Font: {font.Name} — {font.DataLength} bytes");
        }

        // Custom bitmap font: no TrueType program, glyph rectangles sample an atlas texture. The
        // atlas is decoded on this worker thread; the host only turns the RGBA bytes into a bitmap.
        var atlasEntry = FontAtlas.TryResolve(context.Catalog, entry.File, font)
            ?? throw new EmptyAssetException(
                $"Font '{font.Name}' is a custom bitmap font with {font.Glyphs.Count} glyphs, but its atlas texture could not be resolved.");
        var atlas = Texture2DView.Read(atlasEntry);
        var pixels = atlas.ReadPreviewPixels(
            new PreviewImageRequest(0, 0, atlas.Info.Width, atlas.Info.Height, atlas.Info.Width, atlas.Info.Height),
            context.CancellationToken);
        var information = $"Font: {font.Name} — custom bitmap font, {font.Glyphs.Count} glyphs\n" +
                          $"Atlas: {atlasEntry.Name} ({atlas.Info.Width}x{atlas.Info.Height}, {atlas.Info.Format})";
        return AssetPreview.FontPreview(new FontPreviewData(font, pixels), font.Name, information);
    }
}
