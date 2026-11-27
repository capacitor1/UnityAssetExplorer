using UnityAssetExplorer.Core.Assets.Common;
using UnityAssetExplorer.Core.Assets.Texture2D;
using UnityAssetExplorer.Core.Export;
using UnityAssetExplorer.Core.Session;

namespace UnityAssetExplorer.Core.Assets.Sprite;

/// <summary>An unpacked sprite plus the name resolved from its render data.</summary>
public readonly record struct SpriteImageResult(SpriteImage Image, string Name, Texture2DInfo TextureInfo);

/// <summary>
/// Builds the final sprite image (atlas selection, split alpha, crop, packing, Tight mask) once for
/// both export and preview. Hosts that need a pixel preview therefore do not duplicate atlas rules.
/// </summary>
public static class SpriteImageBuilder
{
    public static SpriteImageResult Build(AssetExportContext context, AssetEntry entry,
        Func<Texture2DView, CancellationToken, byte[]>? decode = null,
        CancellationToken? cancellationToken = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(entry);

        var token = cancellationToken ?? context.CancellationToken;
        token.ThrowIfCancellationRequested();
        var info = SpriteView.Read(entry, token).Info;
        var owner = entry.File;
        var atlasEntry = info.SpriteAtlas.IsNull ? context.FindSpriteAtlas(entry, token) :
            context.Resolve(info.SpriteAtlas, entry.File)
                ?? throw new InvalidDataException(
                    $"Sprite '{info.Name}' atlas {info.SpriteAtlas} was not found.");
        if (atlasEntry is not null)
        {
            var atlas = context.GetSpriteAtlas(atlasEntry, token);
            if (info.RenderDataKey is not { } key || !atlas.RenderData.TryGetValue(key, out var data))
            {
                throw new InvalidDataException(
                    $"Sprite '{info.Name}' exact render-data key {info.RenderDataKey} is missing from atlas '{atlas.Name}'.");
            }

            owner = atlasEntry.File;
            info = info with
            {
                Texture = data.Texture,
                AlphaTexture = data.AlphaTexture,
                TextureRectX = data.TextureRect.X,
                TextureRectY = data.TextureRect.Y,
                TextureRectWidth = data.TextureRect.Z,
                TextureRectHeight = data.TextureRect.W,
                TextureRectOffset = data.TextureRectOffset,
                SettingsRaw = data.SettingsRaw,
                DownscaleMultiplier = data.DownscaleMultiplier,
            };
        }

        if (!info.HasTexture)
        {
            throw new EmptyAssetException($"Sprite '{info.Name}' has no texture.");
        }

        var texture = ReadTexture(context, info.Texture, owner, info.Name);
        var source = decode is null ? texture.DecodeMip0() : decode(texture, token);
        // A custom decoder may hand back a cropped/stale buffer; the cutter indexes the full RGBA
        // image by texture dimensions, so reject a short one here instead of faulting inside it.
        var required = checked((long)texture.Info.Width * texture.Info.Height * 4);
        if (source.Length < required)
        {
            throw new InvalidDataException(
                $"Sprite '{info.Name}' decoded texture is {source.Length} bytes; {required} are required.");
        }
        if (!info.AlphaTexture.IsNull)
        {
            var alpha = ReadTexture(context, info.AlphaTexture, owner, info.Name);
            if (alpha.Info.Width != texture.Info.Width || alpha.Info.Height != texture.Info.Height)
            {
                throw new InvalidDataException(
                    $"Sprite '{info.Name}' split-alpha dimensions differ from its texture.");
            }

            var alphaPixels = decode is null ? alpha.DecodeMip0() : decode(alpha, token);
            // The preview decoder may return a cropped region; a shorter alpha buffer would make
            // the loop below read past it and escape as an uncaught IndexOutOfRangeException.
            if (alphaPixels.Length < source.Length)
            {
                throw new InvalidDataException(
                    $"Sprite '{info.Name}' split-alpha pixel data is shorter ({alphaPixels.Length}) than its texture ({source.Length}).");
            }

            for (var i = 0; i < source.Length; i += 4)
            {
                if ((i & 4095) == 0)
                {
                    token.ThrowIfCancellationRequested();
                }

                source[i + 3] = alphaPixels[i]; // ETC1 split alpha is carried in the red channel.
            }
        }

        return new(SpriteImageCutter.Cut(source, texture.Info.Width, texture.Info.Height, info,
            token), info.Name, texture.Info);
    }

    private static Texture2DView ReadTexture(AssetExportContext context, PPtr pointer, AssetFile owner, string name)
    {
        context.CancellationToken.ThrowIfCancellationRequested();
        var entry = context.Resolve(pointer, owner)
            ?? throw new InvalidDataException(
                $"Sprite '{name}' texture {pointer} was not found in the atlas/asset owner file.");
        return Texture2DView.Read(entry);
    }
}
