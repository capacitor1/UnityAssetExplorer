using UnityAssetExplorer.Core.Assets.Animation.AnimatorController;
using UnityAssetExplorer.Core.Assets.Common;
using UnityAssetExplorer.Core.Assets.SkinnedMeshRenderer;
using UnityAssetExplorer.Core.Formats.SerializedFile;
using UnityAssetExplorer.Core.Plugins;

namespace UnityAssetExplorer.Core.Games.Hsr.Plugins;

/// <summary>Honkai: Star Rail CBT2 per-type layout facts and type plugins.</summary>
public static class HsrCbt2Plugins
{
    public static IReadOnlyList<IAssetTypePlugin> TypePlugins { get; } = Array.AsReadOnly<IAssetTypePlugin>(
    [
        // CBT2 clips use the HSR encoded ACL/binding tail, but their index array is Int32 and
        // the event list is not followed by the live build's four opaque bytes.
        new HsrAnimationClipPlugin("hoyo.hsr.cbt2.animation-clip", opaqueTrailerSize: 0),
        // CBT2 keeps the private motion-skeleton mode without live HSR's opaque tail.
        new HsrAnimatorPlugin("hoyo.hsr.cbt2.animator", hasOpaqueTail: false),
    ]);

    public static IAssetHintProvider HintProvider { get; } = new HsrCbt2AssetHintProvider();

    private sealed class HsrCbt2AssetHintProvider : IAssetHintProvider
    {
        public string Name => "hoyo.hsr.cbt2.type-layouts";

        public AssetHints GetHints(SerializedType type, AssetHints defaults)
        {
            if (type.ClassId == (int)ClassId.AnimatorController && type.Type is null)
            {
                // CBT2 controllers serialize the stock 2019 state-machine behaviour tables and
                // multi-threaded flag; they do not have live HSR's 16-byte tail.
                return defaults.With(new Dictionary<string, bool>
                {
                    [AnimatorControllerLayoutHints.HasBehaviourVectorDescription] = true,
                    [AnimatorControllerLayoutHints.HasStateMachineBehaviours] = true,
                    [AnimatorControllerLayoutHints.HasMultiThreadedStateMachine] = true,
                });
            }
            if (type.ClassId == (int)ClassId.SkinnedMeshRenderer)
            {
                // Every local CBT2 SMR has four bytes after the stock fields. Their meaning is
                // not established, so they stay an explicitly declared opaque trailer.
                return defaults.With(integers: new Dictionary<string, int>
                {
                    [SkinnedMeshRendererLayoutHints.OpaqueTrailerSize] = 4,
                });
            }
            // CBT2 Shaders are stock Unity 2019 shaders: real samples parse exactly without
            // live HSR's register-space/sampler/platform-info extensions.
            return defaults;
        }
    }
}
