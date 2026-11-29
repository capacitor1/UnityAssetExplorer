using UnityAssetExplorer.Core.Assets.AssetBundle;
using UnityAssetExplorer.Core.Assets.Common;
using UnityAssetExplorer.Core.Games.Guilongchao.Containers;

namespace UnityAssetExplorer.Core.Games.Guilongchao;

/// <summary>
/// Explicitly selected GuiLongChao host composition. A <c>.dab</c> file is a concatenation of
/// UnityFS units with a private 12-byte header record, a zero-initialized LZ4 window and a rotation
/// cipher over the leading LZ4 control bytes. SerializedFiles are standard Unity 2021.3 objects
/// with their own version string and TypeTrees, so only the AssetBundle field order differs.
/// </summary>
public static class GuilongchaoPlugin
{
    public const string PluginId = "enc.guilongchao";
    public const string PluginDisplayName = "GuiLongChao";

    public static GamePlugin Create()
        => new(PluginId, PluginDisplayName, [new GuilongchaoBundleHandler()], hints: Hints);

    /// <summary>
    /// GuiLongChao's AssetBundle serializes <c>m_PathFlags</c> after <c>m_ExplicitDataLayout</c>
    /// rather than directly after <c>m_Name</c>, so the naive preload-table skip must be disabled.
    /// AnimationClip quantized/predict clip presence is detected from each file's TypeTree.
    /// </summary>
    internal static AssetHints Hints { get; } = new(new Dictionary<string, bool>(StringComparer.Ordinal)
    {
        [AssetBundleLayoutHints.NoPathFlagsAfterName] = true,
    });
}
