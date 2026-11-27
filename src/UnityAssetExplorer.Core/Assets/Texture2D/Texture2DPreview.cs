using System.Globalization;
using UnityAssetExplorer.Core.Preview;
using UnityAssetExplorer.Core.Session;

namespace UnityAssetExplorer.Core.Assets.Texture2D;

public sealed class Texture2DPreview : IAssetPreviewProvider
{
    public int ClassId => (int)Formats.SerializedFile.ClassId.Texture2D;
    public AssetPreview Create(AssetPreviewContext context, AssetEntry entry)
    {
        context.CancellationToken.ThrowIfCancellationRequested();
        var texture = Texture2DView.Read(entry);
        return AssetPreview.Image(new TextureImage(texture),
            BuildInfo(texture.Info, texture.Info.Width, texture.Info.Height));
    }

    /// <summary>AnimeStudio-style texture information shown in the preview's top-left overlay.</summary>
    public static string BuildInfo(Texture2DInfo info, int width, int height, string? prefix = null)
    {
        ArgumentNullException.ThrowIfNull(info);
        var text = prefix is null ? string.Empty : prefix + "\n";
        text += string.Create(CultureInfo.InvariantCulture,
            $"Width: {width}\nHeight: {height}\nFormat: {info.Format}\nFilter Mode: ");
        text += info.FilterMode switch
        {
            0 => "Point",
            1 => "Bilinear",
            2 => "Trilinear",
            _ => info.FilterMode.ToString(CultureInfo.InvariantCulture),
        };
        text += string.Create(CultureInfo.InvariantCulture,
            $"\nAnisotropic level: {info.AnisotropicLevel}\nMip map bias: {info.MipMapBias:R}\nWrap mode: ");
        text += info.WrapMode switch
        {
            0 => "Repeat",
            1 => "Clamp",
            2 => "Mirror",
            3 => "Mirror Once",
            _ => info.WrapMode.ToString(CultureInfo.InvariantCulture),
        };
        return text + string.Create(CultureInfo.InvariantCulture, $"\nMip Count: {info.MipCount}");
    }

    private sealed class TextureImage(Texture2DView view) : IPreviewImageSource
    {
        public int Width => view.Info.Width;
        public int Height => view.Info.Height;
        public PreviewImagePixels ReadPixels(PreviewImageRequest request, CancellationToken cancellationToken = default)
            => view.ReadPreviewPixels(request, cancellationToken);
    }
}
