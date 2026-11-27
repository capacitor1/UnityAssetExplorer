using UnityAssetExplorer.Core.Assets.Texture2D;
using UnityAssetExplorer.Core.Preview;
using UnityAssetExplorer.Core.Session;

namespace UnityAssetExplorer.Core.Assets.Sprite;

public sealed class SpritePreview : IAssetPreviewProvider
{
    public int ClassId => (int)Formats.SerializedFile.ClassId.Sprite;
    public AssetPreview Create(AssetPreviewContext context, AssetEntry entry)
    {
        var result = SpriteImageBuilder.Build(context.Exports, entry, static (texture, token) =>
            texture.ReadPreviewPixels(new(0, 0, texture.Info.Width, texture.Info.Height,
                texture.Info.Width, texture.Info.Height), token).Rgba, context.CancellationToken);
        return AssetPreview.Image(new ResidentPreviewImage(result.Image.Pixels, result.Image.Width, result.Image.Height),
            Texture2DPreview.BuildInfo(result.TextureInfo, result.Image.Width, result.Image.Height,
                "Sprite: " + result.Name));
    }
}
