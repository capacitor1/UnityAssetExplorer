// Per-type layout facts: AnimeStudio/Classes readers (MIT). See THIRD-PARTY-NOTICES.md.
using UnityAssetExplorer.Core.Assets.Animation.AnimationClip;
using UnityAssetExplorer.Core.Assets.Animation.Animator;
using UnityAssetExplorer.Core.Assets.Animation.AnimatorController;
using UnityAssetExplorer.Core.Assets.Animation.Avatar;
using UnityAssetExplorer.Core.Assets.Common;
using UnityAssetExplorer.Core.Assets.Material;
using UnityAssetExplorer.Core.Assets.Mesh;
using UnityAssetExplorer.Core.Assets.MeshRenderer;
using UnityAssetExplorer.Core.Assets.SkinnedMeshRenderer;
using UnityAssetExplorer.Core.Assets.Texture2D;
using UnityAssetExplorer.Core.Formats.SerializedFile;

namespace UnityAssetExplorer.Core.Games.Zzz;

/// <summary>
/// Zenless Zone Zero's per-type layout facts. The plugin is selected explicitly; no other
/// game receives these flags. Type hashes are the exact facts observed in the local samples
/// where AnimeStudio also keys on them.
/// </summary>
internal sealed class ZzzAssetHintProvider : IAssetHintProvider
{
    private const string ZzzMaterialHash = "6BDB1CD05E80C82ABB24930CD37AEE88";
    private const string ZzzSkinnedMeshRendererHash = "BFA28DBFE9993C2ABE21B3408666CFD3";
    private const string ZzzCharacterControllerHash = "9860551FBCD452140FD34D9A51C380DE";

    public string Name => "hoyo.zzz.type-layouts";

    public AssetHints GetHints(SerializedType type, AssetHints defaults)
    {
        switch (type.ClassId)
        {
            case (int)ClassId.Texture2D:
                return defaults.With(new Dictionary<string, bool>
                {
                    [TextureLayoutHints.HasIsPreProcessed] = true,
                    [TextureLayoutHints.HasIsCompressed] = true,
                    [TextureLayoutHints.HasExternalMipRelativeIndex] = true,
                });

            case (int)ClassId.Mesh:
                return defaults.With(new Dictionary<string, bool>
                {
                    [MeshLayoutHints.HasMetricsDirty] = true,
                    [MeshLayoutHints.HasCloseDynamicCompression] = true,
                    [MeshLayoutHints.HasCompressLevelFields] = true,
                    [MeshLayoutHints.HasLatePackSkinData] = true,
                    [MeshLayoutHints.HasBvhFields] = true,
                    // AnimeStudio stops at the same point and leaves any trailing bytes unread;
                    // the local meshes carry 8 or 25,828 opaque bytes after the stream table.
                    [MeshLayoutHints.PreserveOpaqueTail] = true,
                });

            case (int)ClassId.Material:
                return Convert.ToHexString(type.OldTypeHash ?? []) == ZzzMaterialHash
                    ? defaults.With(new Dictionary<string, bool>
                    {
                        [MaterialLayoutHints.HasEnabledPassMask] = true,
                    })
                    : defaults;

            case (int)ClassId.MeshRenderer:
                return defaults.With(new Dictionary<string, bool>
                {
                    [RendererLayoutHints.HasRayTraceProcedural] = true,
                    [RendererLayoutHints.HasHizCullingFields] = true,
                }, new Dictionary<string, int>
                {
                    // The local ZZZ MeshRenderer type serializes 20 bytes after the additional
                    // vertex stream. AnimeStudio leaves the same bytes unread; preserve them
                    // as a declared opaque trailer instead of interpreting their values.
                    [MeshRendererLayoutHints.OpaqueTrailerSize] = 20,
                });

            case (int)ClassId.SkinnedMeshRenderer:
            {
                var hash = Convert.ToHexString(type.OldTypeHash ?? []);
                var flags = new Dictionary<string, bool>
                {
                    [RendererLayoutHints.HasRayTraceProcedural] = true,
                    [RendererLayoutHints.HasHizCullingFields] = true,
                    [SkinnedMeshRendererLayoutHints.HasSortingFudge] = true,
                };
                if (hash == ZzzSkinnedMeshRendererHash)
                    flags[RendererLayoutHints.HasCullingDistance] = true;
                return defaults.With(flags);
            }

            case (int)ClassId.Animator:
                // AnimeStudio's stock Animator reader leaves 36/40 bytes in the local objects.
                // Keep the complete unparsed tail instead of failing the avatar/controller link.
                return defaults.With(new Dictionary<string, bool>
                {
                    [AnimatorLayoutHints.HasOpaqueTail] = true,
                });

            case (int)ClassId.Avatar:
                return defaults.With(new Dictionary<string, bool>
                {
                    [AvatarLayoutHints.HasUseNextLevelForRootMotionSkeleton] = true,
                });

            case (int)ClassId.AnimatorController:
            {
                var flags = new Dictionary<string, bool>
                {
                    [AnimatorControllerLayoutHints.HasTransitionAutoOffset] = true,
                    [AnimatorControllerLayoutHints.HasBehaviourVectorDescription] = true,
                    [AnimatorControllerLayoutHints.HasStateMachineBehaviours] = true,
                    [AnimatorControllerLayoutHints.HasMultiThreadedStateMachine] = true,
                };
                if (Convert.ToHexString(type.OldTypeHash ?? []) == ZzzCharacterControllerHash)
                    flags[AnimatorControllerLayoutHints.HasValueConstantTypeId] = true;
                return defaults.With(flags);
            }

            case (int)ClassId.AnimationClip:
                return defaults.With(new Dictionary<string, bool>
                {
                    [AnimationClipLayoutHints.HasShortIndexArray] = true,
                    [AnimationClipLayoutHints.HasReducedDeltaValue] = true,
                    [AnimationClipLayoutHints.HasSplitTransformScalarAcl] = true,
                    [AnimationClipLayoutHints.HasStreamingInfo] = true,
                });

            default:
                return defaults;
        }
    }
}
