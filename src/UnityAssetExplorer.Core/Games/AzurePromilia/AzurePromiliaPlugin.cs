using UnityAssetExplorer.Core.Assets.Animation.AnimationClip;
using UnityAssetExplorer.Core.Assets.Common;
using UnityAssetExplorer.Core.Formats.SerializedFile;
using UnityAssetExplorer.Core.Games.AzurePromilia.Containers;

namespace UnityAssetExplorer.Core.Games.AzurePromilia;

/// <summary>
/// Explicitly selected Azure Promilia host composition. Both the CBT2 and release builds use the
/// same UnityFS + UnityCN encryption with a fixed game key, and their SerializedFiles strip the
/// Unity version string, so no ACL or private asset layout is involved.
/// </summary>
public static class AzurePromiliaPlugin
{
    public const string PluginId = "enc.azurepromilia";
    public const string PluginDisplayName = "Azure Promilia";

    public static GamePlugin Create()
        => new(PluginId, PluginDisplayName,
            [new AzurePromiliaBundleHandler()],
            serializedFilePolicy: SerializedFilePolicy,
            hints: Hints,
            fixedUnityVersion: StrippedUnityVersion);

    internal static ISerializedFilePolicy SerializedFilePolicy { get; } = new AzurePromiliaSerializedFilePolicy();

    /// <summary>
    /// Azure Promilia AnimationClips carry an ACL header (format version, flags, track/sample counts,
    /// sample rate and two byte arrays) between the muscle clip and the binding table. Nothing else
    /// deviates from the stock layout.
    /// </summary>
    internal static AssetHints Hints { get; } = AssetHints.Empty.With(
        flags: new Dictionary<string, bool>(StringComparer.Ordinal)
        {
            [AnimationClipLayoutHints.HasMuscleAclHeader] = true,
        });

    /// <summary>Unity version the stripped builds were compiled with; declared by the plugin only.</summary>
    internal const string StrippedUnityVersion = "2022.3.62f3";
}
