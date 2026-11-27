// Type-hash/field-order facts: the corresponding AnimeStudio/Classes readers (MIT).
// See THIRD-PARTY-NOTICES.md. Per-object boundaries are corroborated against the selected local samples.
using System.Collections.Frozen;
using UnityAssetExplorer.Core.Assets.Common;
using UnityAssetExplorer.Core.Formats.SerializedFile;
using UnityAssetExplorer.Core.Assets.Texture2D;
using UnityAssetExplorer.Core.Assets.Animation.Animator;
using UnityAssetExplorer.Core.Assets.Animation.AnimatorController;
using UnityAssetExplorer.Core.Assets.Animation.AnimationClip;
using UnityAssetExplorer.Core.Assets.Material;
using UnityAssetExplorer.Core.Assets.Mesh;
using UnityAssetExplorer.Core.Assets.MeshRenderer;
using UnityAssetExplorer.Core.Assets.SkinnedMeshRenderer;

namespace UnityAssetExplorer.Core.Games.Genshin;

internal sealed class GenshinAssetHintProvider : IAssetHintProvider
{
    // AnimeStudio PR #142, commit c4711cd1c933a301995f1359fe02028bcb361820 (MIT),
    // corroborated against the marked local sample. This type adds opaque 24-byte/12-byte tails,
    // but does NOT add the older instanced-buffer array. Tail contents have no inferred semantics.
    private const string ExtendedMetadataHash = "8EA866E8248B6A3228054C208F671D38";
    private static readonly FrozenSet<string> SplitKeywords = new[] { "E99740711222CD922E9A6F92FF1EB07A",
        "450A058C218DAF000647948F2F59DA6D", "B239746E4EC6E4D6D7BA27C84178610A",
        "3FD560648A91A99210D5DDF2BE320536", "66839B5040F09A101A02DDDC9E522F23",
        "0B07D09734C07EBABF387D3CBC8BEBF0", ExtendedMetadataHash }.ToFrozenSet(StringComparer.Ordinal);
    private static readonly FrozenSet<string> InstancedBuffers = new[] { "E99740711222CD922E9A6F92FF1EB07A",
        "B239746E4EC6E4D6D7BA27C84178610A", "3FD560648A91A99210D5DDF2BE320536",
        "66839B5040F09A101A02DDDC9E522F23", "0B07D09734C07EBABF387D3CBC8BEBF0" }.ToFrozenSet(StringComparer.Ordinal);
    private static readonly FrozenSet<string> AdditionalBlob = new[] { "B239746E4EC6E4D6D7BA27C84178610A",
        "66839B5040F09A101A02DDDC9E522F23", "0B07D09734C07EBABF387D3CBC8BEBF0", ExtendedMetadataHash }.ToFrozenSet(StringComparer.Ordinal);
    private static readonly FrozenSet<string> ProgramHash = new[] { "66839B5040F09A101A02DDDC9E522F23",
        "0B07D09734C07EBABF387D3CBC8BEBF0", ExtendedMetadataHash }.ToFrozenSet(StringComparer.Ordinal);

    public string Name => "gi-live.serialized-type-layouts";
    public AssetHints GetHints(SerializedType type, AssetHints defaults)
    {
        var hash = Convert.ToHexString(type.OldTypeHash ?? []);
        if (type.ClassId == (int)ClassId.AnimationClip && hash == "44EDF634BC7A2AE115F3EC43A2B7787A")
        {
            // AnimationClip.cs ParseGI: sized relative HumanPose/Clip and database streaming.
            // Corroborated with current installed Clips (v17, raw 2017.4.30f1\n2). No global
            // version uplift and no automatic codec selection. Zero-muscle legacy Clips carry
            // an observed 16-byte opaque tail; its fields are not inferred from zero values.
            return defaults.With(new Dictionary<string, bool>
            {
                [AnimationClipLayoutHints.HasSizeTaggedMuscleClip] = true,
                [AnimationClipLayoutHints.HasInlineAclClip] = true,
            }, new Dictionary<string, int>
            {
                [AnimationClipLayoutHints.ZeroMuscleOpaqueTrailerSize] = 16,
            });
        }
        if (type.ClassId == (int)ClassId.Animator)
        {
            // The GI engine appends a 12-byte PPtr after the controller on top of the stock
            // Unity 2017.4 layout. The observed type hash is an explicit fact, but other GI
            // Animator type hashes may carry the same engine extension; the reader only accepts
            // the optional field when the object is exactly 12 bytes longer than stock.
            var animatorHints = new Dictionary<string, bool>
            {
                [AnimatorLayoutHints.OptionalFbikAvatarBySize] = true,
            };
            if (hash == "C22C8E118CBD7855DD9DF23A71F91FBC")
                animatorHints[AnimatorLayoutHints.HasFbikAvatar] = true;
            return defaults.With(animatorHints);
        }
        if (type.ClassId == (int)ClassId.AnimatorController && hash == "6226663645CFE20F51EFFE2F89DDB650")
        {
            // GI controller has blend-tree triangle arrays (96-byte elements) between
            // BlendDirectData and ClipID, plus the documented behaviour/multithreaded tail.
            // The exact object is 6,092/6,092 bytes; standard controllers keep their stock layout.
            return defaults.With(new Dictionary<string, bool>
            {
                [AnimatorControllerLayoutHints.HasBlendTreeTriangles] = true,
                [AnimatorControllerLayoutHints.HasBehaviourVectorDescription] = true,
                [AnimatorControllerLayoutHints.HasStateMachineBehaviours] = true,
                [AnimatorControllerLayoutHints.HasMultiThreadedStateMachine] = true,
            });
        }
        if (type.ClassId == (int)ClassId.Material && hash == "E1EE5B1091AC21B95BAED1351F8FB1C2")
            return defaults.With(new Dictionary<string, bool> { [MaterialLayoutHints.HasTexEnvOpaque4ByteTrailer] = true });
        if (type.ClassId == (int)ClassId.Mesh && hash == "7CDA0F2E6742C9B0F2A194EDDE97CBE2")
        {
            // Mesh.cs:646-665/799-820 and the observed index/vertex/tail boundaries agree.
            // The legacy skin count and m_CurrentChannels are still present; the vertex table
            // uses the 2017 format encoding and color-before-UV order. Do not promote this Mesh
            // to 2019: it has neither the 2019 bone-AABB/variable-weight fields nor stream data.
            return defaults.With(new Dictionary<string, bool>
            {
                [MeshLayoutHints.HasPackSkinDataToUv2Uv3] = true,
                [MeshLayoutHints.HasLegacySkin] = true,
                [MeshLayoutHints.HasBlendWeightChannels] = false,
                [MeshLayoutHints.HasMetrics] = true,
                [MeshLayoutHints.HasMetricsDirty] = true,
                [MeshLayoutHints.HasCloseDynamicCompression] = true,
                [MeshLayoutHints.HasStreamingMeshFlag] = true,
                [VertexLayoutHints.HasCurrentChannels] = true,
            }, new Dictionary<string, int>
            {
                [VertexLayoutHints.FormatEncoding] = (int)VertexFormatEncoding.Unity2017,
                [VertexLayoutHints.AttributeOrder] = (int)VertexAttributeOrder.ColorBeforeUv,
            });
        }
        if ((type.ClassId == (int)ClassId.SkinnedMeshRenderer && hash == "D74087651CCCC56B59DCDAC73BE06D71") ||
            (type.ClassId == (int)ClassId.MeshRenderer && hash == "F4758A46413F690AFD7985EBB105E9F4"))
        {
            // Renderer.cs declares the middle fields. Both observed hashes carry the new
            // 23-byte control sequence aligned to 24, not the older 19-byte sequence. No scan
            // for FFFF or global Unity-version uplift is used. Unknown per-object tails remain
            // opaque: 24 bytes after the skinned dirty-AABB alignment, 28 after static streams.
            return defaults.With(new Dictionary<string, bool>
            {
                [RendererLayoutHints.HasAdditionalControlFields] = true,
                [RendererLayoutHints.HasAllowPerMaterialProp] = true,
                [RendererLayoutHints.HasTerrainTessInfo] = true,
                [RendererLayoutHints.HasVertexLightInForward] = true,
                [RendererLayoutHints.HasCombineSubMeshInGeoPass] = true,
                [RendererLayoutHints.HasMeshShowQuality] = true,
                [RendererLayoutHints.HasDistanceRatios] = true,
                [RendererLayoutHints.HasMaterialLayers] = true,
                [RendererLayoutHints.HasUseHighestMip] = true,
            }, new Dictionary<string, int>
            {
                [type.ClassId == (int)ClassId.SkinnedMeshRenderer
                    ? SkinnedMeshRendererLayoutHints.OpaqueTrailerSize : MeshRendererLayoutHints.OpaqueTrailerSize]
                    = type.ClassId == (int)ClassId.SkinnedMeshRenderer ? 24 : 28,
            });
        }
        if (type.ClassId == (int)ClassId.Texture2D && hash == "1D52BB98AA5F54C67C22C39E8B2E400F")
        {
            // Current player metadata reports 2017.4.30f1, but carries the streaming-mipmap
            // fields and a UInt64 resource offset. Proven by all 177 textures in 05097966.
            return defaults.With(new Dictionary<string, bool>
            {
                [TextureLayoutHints.HasStreamingMipmaps] = true,
                [TextureLayoutHints.HasStreamingMipmapsPriority] = true,
                [TextureLayoutHints.StreamingOffset64Bit] = true,
            });
        }
        if (type.ClassId != (int)ClassId.Shader) return defaults;
        var updatedProgram = SplitKeywords.Contains(hash) || InstancedBuffers.Contains(hash);
        var sizes = new Dictionary<string, int>();
        if (updatedProgram) sizes["shader.gpuProgramVersionCeiling"] = 201806140;
        if (hash == ExtendedMetadataHash)
        {
            sizes["shader.subProgramTrailerSize"] = 24;
            sizes["shader.passTrailerSize"] = 12;
            sizes["shader.opaqueFooterSize"] = 36;
        }
        return new AssetHints(new Dictionary<string, bool>
        {
            ["shader.uncompressedBlob"] = true,
            ["shader.blobDataBlocksAfterSentinel"] = true,
            ["shader.splitKeywordIndices"] = SplitKeywords.Contains(hash),
            ["shader.hasInstancedStructuredBuffers"] = InstancedBuffers.Contains(hash),
            ["shader.hasAdditionalBlobFlag"] = AdditionalBlob.Contains(hash),
            ["shader.hasProgramHash"] = ProgramHash.Contains(hash),
            ["shader.preserveOpaqueConsolePrograms"] = hash == ExtendedMetadataHash,
        }, sizes);
    }
}
