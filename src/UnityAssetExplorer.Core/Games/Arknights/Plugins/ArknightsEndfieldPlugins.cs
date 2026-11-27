using UnityAssetExplorer.Core.Assets.Animation.AnimationClip;
using UnityAssetExplorer.Core.Assets.Animation.Animator;
using UnityAssetExplorer.Core.Assets.AssetBundle;
using UnityAssetExplorer.Core.Assets.Common;
using UnityAssetExplorer.Core.Assets.Material;
using UnityAssetExplorer.Core.Assets.Mesh;
using UnityAssetExplorer.Core.Assets.Shader;
using UnityAssetExplorer.Core.Assets.SkinnedMeshRenderer;
using UnityAssetExplorer.Core.Assets.Texture2D;
using UnityAssetExplorer.Core.Formats.SerializedFile;
using UnityAssetExplorer.Core.Plugins;

namespace UnityAssetExplorer.Core.Games.Arknights.Plugins;

/// <summary>
/// Endfield's per-type layout facts. Applying these only to the owning ClassId keeps standard
/// Unity objects inside the same CHK on the default layout.
/// </summary>
internal sealed class ArknightsEndfieldHintProvider : IAssetHintProvider
{
    private static readonly Dictionary<string, bool> Texture = new()
    {
        [TextureLayoutHints.HasTextureGroup] = true,
    };

    private static readonly Dictionary<string, bool> Material = new()
    {
        [MaterialLayoutHints.HasUvSetIndex] = true,
        [MaterialLayoutHints.HasSubsurfaceProfile] = true,
    };

    private static readonly Dictionary<string, bool> Mesh = new()
    {
        [MeshLayoutHints.HasCollisionMeshFields] = true,
        [MeshLayoutHints.HasMeshMetrics2] = true,
        [MeshLayoutHints.HasBonesPerVertex] = true,
        [MeshLayoutHints.HasPackedNormals101010] = true,
    };

    private static readonly Dictionary<string, bool> Renderer = new()
    {
        [RendererLayoutHints.HasExtraCharacterRenderFields] = true,
        [RendererLayoutHints.HasRenderFoliageOccluder] = true,
        [RendererLayoutHints.HasPlatformSpecificCastShadows] = true,
        [RendererLayoutHints.HasShadowProxyMesh] = true,
        [RendererLayoutHints.HasPerRendererLightingFields] = true,
    };

    private static readonly Dictionary<string, bool> AssetBundle = new()
    {
        [AssetBundleLayoutHints.HasPathFlags] = true,
    };

    private static readonly Dictionary<string, int> ShaderCodec = new()
    {
        [ShaderLayoutHints.StreamingProgramBlobCompression] = (int)ShaderProgramBlobCompression.Zstd,
    };

    private static readonly Dictionary<string, bool> Shader = new()
    {
        [ShaderLayoutHints.HasDescriptorSetParams] = true,
        [ShaderLayoutHints.HasExtraInstancingVariantFlags] = true,
        [ShaderLayoutHints.HasDifferentMaterialCbKeywordNames] = true,
        [ShaderLayoutHints.HasShaderLodStreaming] = true,
        [ShaderLayoutHints.HasCompressionType] = true,
        [ShaderLayoutHints.HasCombinedStageProgram] = true,
        [ShaderLayoutHints.HasStreamingProgramBlob] = true,
    };

    public string Name => "arknights.endfield.type-layouts";

    public AssetHints GetHints(SerializedType type, AssetHints defaults)
    {
        return type.ClassId switch
        {
            (int)ClassId.Texture2D => defaults.With(Texture),
            (int)ClassId.Material => defaults.With(Material),
            (int)ClassId.Mesh => defaults.With(Mesh),
            (int)ClassId.MeshRenderer => defaults.With(Renderer),
            (int)ClassId.SkinnedMeshRenderer => defaults.With(Renderer, new Dictionary<string, int>
            {
                [SkinnedMeshRendererLayoutHints.OpaqueTrailerSize] = 12,
            }),
            (int)ClassId.AssetBundle => defaults.With(AssetBundle),
            (int)ClassId.Shader => defaults.With(Shader, ShaderCodec),
            _ => defaults,
        };
    }
}

/// <summary>Explicit Endfield plugin set. The list is composed by the host; no dynamic loading.</summary>
public static class ArknightsEndfieldPlugins
{
    public static IReadOnlyList<IAssetTypePlugin> TypePlugins { get; } = Array.AsReadOnly<IAssetTypePlugin>(
    [
        new EndfieldAnimationClipPlugin(),
        new EndfieldAnimatorPlugin(),
    ]);

    public static IAssetHintProvider HintProvider { get; } = new ArknightsEndfieldHintProvider();
}
