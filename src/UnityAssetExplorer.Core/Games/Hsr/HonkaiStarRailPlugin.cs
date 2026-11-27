using UnityAssetExplorer.Core.Formats.Container.Bundle;
using UnityAssetExplorer.Core.Games.Hsr.Containers;
using UnityAssetExplorer.Core.Games.Hsr.Plugins;

namespace UnityAssetExplorer.Core.Games.Hsr;

/// <summary>Explicitly selected Honkai: Star Rail host composition. Behaviour lives in plugins.</summary>
public static class HonkaiStarRailPlugin
{
    public const string PluginId = "hoyo.hsr";
    public const string PluginDisplayName = "Honkai: Star Rail";

    public static GamePlugin Create(IBundleBlockDecoder? oodle = null)
        => new(PluginId, PluginDisplayName,
            [new HsrBlockContainerHandler(oodle)],
            new HsrSerializedFilePolicy(),
            hintProvider: HsrPlugins.HintProvider,
            typePlugins: HsrPlugins.TypePlugins);
}
