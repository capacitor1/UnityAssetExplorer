using System.Numerics;
using UnityAssetExplorer.Core.Assets.Common;
using UnityAssetExplorer.Core.IO;

namespace UnityAssetExplorer.Core.Assets.Sprite;

public enum SpritePackingMode { Tight, Rectangle }
public enum SpritePackingRotation { None, FlipHorizontal, FlipVertical, Rotate180, Rotate90 }

/// <summary>Unity's exact GUID/local-id key, shared by Sprite and SpriteAtlas.</summary>
public readonly record struct SpriteRenderDataKey(Guid Guid, long LocalIdentifier);

/// <summary>Local XY positions and triangle indices used for the non-antialiased Tight mask.</summary>
public sealed record SpriteGeometry(Vector2[] Positions, uint[] Triangles);

/// <summary>Validated serialized morph data, retained without applying an unspecified shape weight.</summary>
public sealed record SpriteBlendShapeData(IRandomAccessSource SerializedData,
    int VertexCount, int FrameCount, int ChannelCount, int FullWeightCount);

/// <summary>The render data required for cropping, unpacking and masking a sprite.</summary>
public sealed record SpriteInfo(string Name, PPtr Texture, PPtr AlphaTexture, PPtr SpriteAtlas,
    float TextureRectX, float TextureRectY, float TextureRectWidth, float TextureRectHeight,
    uint SettingsRaw, float DownscaleMultiplier)
{
    public bool Packed => (SettingsRaw & 1) != 0;
    public SpritePackingMode PackingMode => (SpritePackingMode)((SettingsRaw >> 1) & 1);
    public SpritePackingRotation PackingRotation => (SpritePackingRotation)((SettingsRaw >> 2) & 15);
    public bool IsRotated => Packed && PackingRotation != SpritePackingRotation.None;
    public bool HasTexture => !Texture.IsNull;
    public SpriteRenderDataKey? RenderDataKey { get; init; }
    public float RectWidth { get; init; } = TextureRectWidth;
    public float RectHeight { get; init; } = TextureRectHeight;
    public float PixelsToUnits { get; init; } = 1;
    public Vector2 Pivot { get; init; } = new(0.5f);
    public Vector2 TextureRectOffset { get; init; }
    public SpriteGeometry? Geometry { get; init; }
    public bool? IsPolygon { get; init; }
    public SpriteBlendShapeData? BlendShapes { get; init; }
    /// <summary>Through downscaleMultiplier only; physics/bone/editor trailers remain in the original object.</summary>
    public long RenderDataBytesConsumed { get; init; }
}
