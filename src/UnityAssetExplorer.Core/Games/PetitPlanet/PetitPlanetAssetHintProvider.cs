// Type-layout facts: the corresponding AnimeStudio/Classes readers (MIT), extended with the
// Release build's serialized fields. See THIRD-PARTY-NOTICES.md. When the file carries a
// TypeTree, each optional field is selected by its declared name; the no-TypeTree fallback is
// exactly the AnimeStudio HYG branch, so an older stripped CBT build is not reinterpreted.
using UnityAssetExplorer.Core.Assets.Animation.AnimationClip;
using UnityAssetExplorer.Core.Assets.AssetBundle;
using UnityAssetExplorer.Core.Assets.Common;
using UnityAssetExplorer.Core.Assets.Mesh;
using UnityAssetExplorer.Core.Assets.MeshRenderer;
using UnityAssetExplorer.Core.Assets.Shader;
using UnityAssetExplorer.Core.Assets.SkinnedMeshRenderer;
using UnityAssetExplorer.Core.Assets.Texture2D;
using UnityAssetExplorer.Core.Formats.SerializedFile;

namespace UnityAssetExplorer.Core.Games.PetitPlanet;

internal sealed class PetitPlanetAssetHintProvider : IAssetHintProvider
{
    public string Name => "hoyo.petitplanet.serialized-type-layouts";

    public AssetHints GetHints(SerializedType type, AssetHints defaults)
    {
        var fields = FieldNames(type);
        var flags = new Dictionary<string, bool>();
        switch (type.ClassId)
        {
            case (int)ClassId.AssetBundle:
                // The TypeTree places m_PathFlags after m_Dependencies, not directly after m_Name.
                flags[AssetBundleLayoutHints.NoPathFlagsAfterName] = true;
                break;

            case (int)ClassId.Texture2D:
                if (fields is null || fields.Contains("m_UseGlobalTrilinearSetting"))
                {
                    flags[TextureLayoutHints.HasGlobalTrilinearSetting] = true;
                    flags[TextureLayoutHints.AlignBeforeStreamingMipmaps] = true;
                    flags[TextureLayoutHints.AlignBeforeImageCount] = true;
                }
                break;

            case (int)ClassId.Texture3D:
                if (fields is null || fields.Contains("m_UseGlobalTrilinearSetting"))
                    flags[TextureLayoutHints.HasGlobalTrilinearSetting] = true;
                break;

            case (int)ClassId.Shader:
                if (fields is null || fields.Contains("compressDictionaries"))
                    flags[ShaderLayoutHints.HasCompressedProgramMetadata] = true;
                break;

            case (int)ClassId.AnimationClip:
                if (fields is not null)
                {
                    if (fields.Contains("m_ReducedDeltaValue"))
                        flags[AnimationClipLayoutHints.HasReducedDeltaValue] = true;
                    if (fields.Contains("m_StreamData"))
                        flags[AnimationClipLayoutHints.HasStreamingInfo] = true;
                    // The ACL clip stores a transform compressed_tracks blob followed by an (often
                    // empty) scalar blob, its curve count, and the database bytes. This is the
                    // split transform/scalar ABI, not the legacy MHY envelope.
                    if (fields.Contains("m_clipData") && fields.Contains("m_databaseData"))
                        flags[AnimationClipLayoutHints.HasSplitTransformScalarAcl] = true;
                    // The physical width of the muscle index array is declared by the element node.
                    if (ShortIndexArray(type) is { } shortIndex)
                        flags[AnimationClipLayoutHints.HasShortIndexArray] = shortIndex;
                }
                break;

            case (int)ClassId.Mesh:
                if (fields is null)
                {
                    flags[MeshLayoutHints.HasFullPrecisionVertexPosition] = true;
                    flags[MeshLayoutHints.HasUseForSoftBody] = true;
                }
                else
                {
                    if (fields.Contains("m_FullPrecisionVertexPosition"))
                        flags[MeshLayoutHints.HasFullPrecisionVertexPosition] = true;
                    if (fields.Contains("m_UseForSoftBody"))
                        flags[MeshLayoutHints.HasUseForSoftBody] = true;
                    if (fields.Contains("m_IsStreamingMesh"))
                        flags[MeshLayoutHints.HasStreamingMeshFlagAfterStreamData] = true;
                }
                break;

            case (int)ClassId.MeshRenderer:
            case (int)ClassId.SkinnedMeshRenderer:
                // AnimeStudio applies these two to every HYG renderer; they are also present in
                // every Release TypeTree sampled so far.
                if (fields is null || fields.Contains("m_UseOverrideAABBForCulling"))
                    flags[RendererLayoutHints.HasUseOverrideAabbForCulling] = true;
                if (fields is null
                    || fields.Contains("m_ViewDistanceRatio") && !fields.Contains("m_ShaderLODDistanceRatio"))
                {
                    flags[RendererLayoutHints.HasSingleViewDistanceRatio] = true;
                }
                if (fields is not null)
                {
                    if (fields.Contains("m_ShadowCasterLightTypes"))
                        flags[RendererLayoutHints.HasShadowCasterLightTypes] = true;
                    if (fields.Contains("m_LightChannelMask"))
                        flags[RendererLayoutHints.HasLightChannelMask] = true;
                    if (fields.Contains("m_IsBRGRenderer") && fields.Contains("m_IsCharacter"))
                        flags[RendererLayoutHints.HasBrgRendererAndCharacterFlags] = true;
                }
                if (type.ClassId == (int)ClassId.MeshRenderer)
                {
                    if (fields is null || fields.Contains("m_EnlightenVertexStream"))
                        flags[MeshRendererLayoutHints.HasEnlightenVertexStream] = true;
                }
                else if (fields is null)
                {
                    flags[SkinnedMeshRendererLayoutHints.HasUpdateBoundsAndSkinningFlags] = true;
                }
                else
                {
                    if (fields.Contains("m_UpdateBoundsWhenOffscreen") || fields.Contains("m_CanSkipSkinning"))
                        flags[SkinnedMeshRendererLayoutHints.HasUpdateBoundsAndSkinningFlags] = true;
                    if (fields.Contains("m_EnableVertexSkinning"))
                        flags[SkinnedMeshRendererLayoutHints.HasEnableVertexSkinning] = true;
                }
                break;
        }

        return flags.Count == 0 ? defaults : defaults.With(flags);
    }

    private static HashSet<string>? FieldNames(SerializedType type)
    {
        if (type.Type is null) return null;
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var node in type.Type.Nodes) names.Add(node.Name);
        return names;
    }

    /// <summary>
    /// Element width of the muscle clip's <c>m_IndexArray</c> as declared by the TypeTree. The
    /// element type sits on the array's <c>data</c> child node; a missing subtree is unknown.
    /// </summary>
    private static bool? ShortIndexArray(SerializedType type)
    {
        if (type.Type is null) return null;
        var nodes = type.Type.Nodes;
        for (var i = 0; i < nodes.Count; i++)
        {
            if (!string.Equals(nodes[i].Name, "m_IndexArray", StringComparison.Ordinal)) continue;
            for (var child = i + 1; child < nodes.Count && nodes[child].Level > nodes[i].Level; child++)
            {
                if (!string.Equals(nodes[child].Name, "data", StringComparison.Ordinal)) continue;
                return nodes[child].Type is "SInt16" or "Int16" or "short";
            }

            return null;
        }

        return null;
    }
}
