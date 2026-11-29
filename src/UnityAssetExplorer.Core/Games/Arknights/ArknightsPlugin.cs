using UnityAssetExplorer.Core.Assets.AssetBundle;
using UnityAssetExplorer.Core.Assets.Common;
using UnityAssetExplorer.Core.Games.Arknights.Containers;

namespace UnityAssetExplorer.Core.Games.Arknights;

/// <summary>Explicitly selected Arknights host composition. Only the UnityFS block codec is private.</summary>
public static class ArknightsPlugin
{
    public const string PluginId = "enc.arknights";
    public const string PluginDisplayName = "Arknights";

    public static GamePlugin Create()
        => new(PluginId, PluginDisplayName, [new ArknightsBundleHandler()], hints: Hints);

    /// <summary>
    /// Arknights serializes <c>m_PathFlags</c> after <c>m_ExplicitDataLayout</c>, not directly after
    /// <c>m_Name</c>; AnimeStudio reads the preload table without the early skip for this game.
    /// </summary>
    internal static AssetHints Hints { get; } = AssetHints.Empty.With(
        flags: new Dictionary<string, bool>(StringComparer.Ordinal)
        {
            [AssetBundleLayoutHints.NoPathFlagsAfterName] = true,
        });
}
