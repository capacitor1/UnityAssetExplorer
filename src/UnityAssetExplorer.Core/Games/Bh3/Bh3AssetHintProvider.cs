using UnityAssetExplorer.Core.Assets.Animation.AnimationClip;
using UnityAssetExplorer.Core.Assets.Animation.Animator;
using UnityAssetExplorer.Core.Assets.Animation.AnimatorController;
using UnityAssetExplorer.Core.Assets.Common;
using UnityAssetExplorer.Core.Assets.Mesh;
using UnityAssetExplorer.Core.Assets.MeshRenderer;
using UnityAssetExplorer.Core.Assets.Shader;
using UnityAssetExplorer.Core.Assets.SkinnedMeshRenderer;
using UnityAssetExplorer.Core.Formats.SerializedFile;

namespace UnityAssetExplorer.Core.Games.Bh3;

/// <summary>Explicit per-type facts for the Honkai Impact 3rd 2017.4 asset layouts.</summary>
internal sealed class Bh3AssetHintProvider : IAssetHintProvider
{
    private const string VertexColorSkinningHash = "413A501B79022BF2DF389A82002FC81F";

    private static readonly Dictionary<string, bool> MeshHighPrecision = new(StringComparer.Ordinal)
    {
        [MeshLayoutHints.HasBh3HighPrecisionFields] = true,
        [MeshLayoutHints.HasMetrics] = true,
        [MeshLayoutHints.HasBh3MeshOptimizedFlag] = true,
    };

    private static readonly Dictionary<string, bool> VertexColorSkinning = new(StringComparer.Ordinal)
    {
        [MeshLayoutHints.HasBh3VertexColorSkinning] = true,
        [MeshLayoutHints.HasPackSkinDataToUv2Uv3] = true,
    };

    private static readonly Dictionary<string, bool> Animator = new(StringComparer.Ordinal)
    {
        [AnimatorLayoutHints.HasFbikAvatar] = true,
    };

    private static readonly Dictionary<string, bool> Renderer = new(StringComparer.Ordinal)
    {
        [RendererLayoutHints.HasBh3ControlFields] = true,
        [RendererLayoutHints.HasUseHighestMip] = true,
    };

    private static readonly Dictionary<string, bool> SkinnedRenderer = new(StringComparer.Ordinal)
    {
        [RendererLayoutHints.HasBh3ControlFields] = true,
        [RendererLayoutHints.HasUseHighestMip] = true,
    };

    private static readonly Dictionary<string, int> SkinnedRendererTrailer = new(StringComparer.Ordinal)
    {
        [SkinnedMeshRendererLayoutHints.OpaqueTrailerSize] = 4,
    };

    private static readonly Dictionary<string, int> MeshRendererTrailer = new(StringComparer.Ordinal)
    {
        [MeshRendererLayoutHints.OpaqueTrailerSize] = 4,
    };

    private static readonly Dictionary<string, bool> AnimationClip = new(StringComparer.Ordinal)
    {
        [AnimationClipLayoutHints.HasMhyInlineAclClip] = true,
    };

    private static readonly Dictionary<string, bool> AnimatorController = new(StringComparer.Ordinal)
    {
        [AnimatorControllerLayoutHints.PreserveOpaqueTail] = true,
    };

    private static readonly Dictionary<string, bool> Shader = new(StringComparer.Ordinal)
    {
        [ShaderLayoutHints.HasBlobDataBlocksAfterSentinel] = true,
        [ShaderLayoutHints.HasUncompressedBlob] = true,
    };

    public string Name => "hoyo.bh3.type-layouts";

    public AssetHints GetHints(SerializedType type, AssetHints defaults)
        => type.ClassId switch
        {
            (int)ClassId.Mesh => VertexColor(type)
                ? defaults.With(MeshHighPrecision).With(VertexColorSkinning)
                : defaults.With(MeshHighPrecision),
            (int)ClassId.Animator => defaults.With(Animator),
            (int)ClassId.MeshRenderer => defaults.With(Renderer, MeshRendererTrailer),
            (int)ClassId.SkinnedMeshRenderer => defaults.With(SkinnedRenderer, SkinnedRendererTrailer),
            (int)ClassId.AnimationClip => defaults.With(AnimationClip),
            (int)ClassId.AnimatorController => defaults.With(AnimatorController),
            (int)ClassId.Shader => defaults.With(Shader),
            _ => defaults,
        };

    private static bool VertexColor(SerializedType type)
        => type.OldTypeHash is { Length: > 0 } hash &&
           Convert.ToHexString(hash) == VertexColorSkinningHash;
}
