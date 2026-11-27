using UnityAssetExplorer.Core.Games.Arknights.Containers;
using UnityAssetExplorer.Core.Games.Arknights.Plugins;
using UnityAssetExplorer.Core.Formats.Container.Bundle;

namespace UnityAssetExplorer.Core.Games.Arknights;

/// <summary>Explicitly selected Arknights: Endfield host composition. Behaviour lives in plugins.</summary>
public static class ArknightsEndfieldPlugin
{
    public const string PluginId = "enc.arknights.endfield";
    public const string PluginDisplayName = "Arknights: Endfield";

    public static GamePlugin Create()
        => new(PluginId, PluginDisplayName,
            [new EndfieldVfsContainerHandler(), new UnityFsContainerHandler()],
            hintProvider: ArknightsEndfieldPlugins.HintProvider,
            typePlugins: ArknightsEndfieldPlugins.TypePlugins);
}
