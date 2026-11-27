using UnityAssetExplorer.Core.Assets.Animation.AnimatorController;
using UnityAssetExplorer.Core.Assets.Common;
using UnityAssetExplorer.Core.Assets.SkinnedMeshRenderer;
using UnityAssetExplorer.Core.Assets.Shader;
using UnityAssetExplorer.Core.Formats.SerializedFile;
using UnityAssetExplorer.Core.Plugins;
using System.Collections.Frozen;

namespace UnityAssetExplorer.Core.Games.Hsr.Plugins;

/// <summary>HSR per-type layout facts and type plugins. Explicitly composed by the host.</summary>
public static class HsrPlugins
{
    public static IReadOnlyList<IAssetTypePlugin> TypePlugins { get; } = Array.AsReadOnly<IAssetTypePlugin>(
    [
        new HsrAnimationClipPlugin(),
        new HsrAnimatorPlugin(),
    ]);

    public static IAssetHintProvider HintProvider { get; } = new HsrAssetHintProvider();

    private sealed class HsrAssetHintProvider : IAssetHintProvider
    {
        // AnimeStudio/Classes/Renderer.cs: no probe-anchor PPtrs for these SR types.
        private static readonly FrozenSet<string> NoProbeAnchorHashes = new[]
        {
            "F622BC5EE0E86D7BDF8C912DD94DCBF5",
            "9255FA54269ADD294011FDA525B5FCAC",
        }.ToFrozenSet(StringComparer.Ordinal);

        // AnimeStudio knows 3086...; 7C19... is present in the local HSR MeshRenderer samples.
        private static readonly FrozenSet<string> StreamingMipmapBiasHashes = new[]
        {
            "3086DE02B7269C6DE7E840C57C244649",
            "7C19C750132203FDCFA2DB7F9424523E",
        }.ToFrozenSet(StringComparer.Ordinal);

        public string Name => "hoyo.hsr.type-layouts";

        public AssetHints GetHints(SerializedType type, AssetHints defaults)
        {
            if (type.ClassId == (int)ClassId.AnimatorController)
            {
                // Both local controllers end with a null 12-byte PPtr plus Int32 1 after the
                // clip table. Preserve it as the declared 16-byte tail.
                return defaults.With(new Dictionary<string, bool>
                {
                    [AnimatorControllerLayoutHints.HasTailTrailer] = true,
                });
            }
            if (type.ClassId == (int)ClassId.Shader && type.Type is null)
            {
                // Theoretical live layout from AnimeStudio/Classes/Shader.cs (no local sample).
                return defaults.With(new Dictionary<string, bool>
                {
                    [ShaderLayoutHints.HasTextureRegisterSpace] = true,
                    [ShaderLayoutHints.HasSamplerSpace] = true,
                    [ShaderLayoutHints.HasBufferRegisterSpace] = true,
                    [ShaderLayoutHints.HasMultiDrawVariant] = true,
                    [ShaderLayoutHints.HasPassKeywordStateMask] = true,
                    [ShaderLayoutHints.HasPlatformInfos] = true,
                    [ShaderLayoutHints.HasExternalBlobPrefix] = true,
                    [ShaderLayoutHints.HasPointerOnlyNonModifiableTextures] = true,
                    [ShaderLayoutHints.HasTrailingShaderInt] = true,
                });
            }
            if (type.ClassId is not ((int)ClassId.MeshRenderer or (int)ClassId.SkinnedMeshRenderer))
                return defaults;
            var hash = Convert.ToHexString(type.OldTypeHash ?? []);
            var flags = new Dictionary<string, bool>
            {
                [RendererLayoutHints.HasSortingRenderFlag] = true,
            };
            if (NoProbeAnchorHashes.Contains(hash))
                flags[RendererLayoutHints.HasNoProbeAnchorFields] = true;
            if (StreamingMipmapBiasHashes.Contains(hash))
                flags[RendererLayoutHints.HasStreamingMipmapBias] = true;
            if (type.ClassId == (int)ClassId.SkinnedMeshRenderer)
            {
                // Local HSR SMRs end with Vector3(1,1,1) + bool; the reference leaves these
                // bytes unread. Preserve them as a declared opaque trailer.
                return defaults.With(flags, new Dictionary<string, int>
                {
                    [SkinnedMeshRendererLayoutHints.OpaqueTrailerSize] = 13,
                });
            }
            return defaults.With(flags);
        }
    }
}
