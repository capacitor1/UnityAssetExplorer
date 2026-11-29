using UnityAssetExplorer.Core.Formats.Container.Bundle;
using UnityAssetExplorer.Core.Games.Hsr.Containers;
using UnityAssetExplorer.Core.Games.Hsr.Plugins;

namespace UnityAssetExplorer.Core.Games.Hsr;

/// <summary>Explicitly selected Honkai: Star Rail CBT2 host composition. Behaviour lives in plugins.</summary>
public static class HonkaiStarRailCbt2Plugin
{
    public const string PluginId = "hoyo.hsr.cbt2";
    public const string PluginDisplayName = "Honkai: Star Rail CBT2";

    public static GamePlugin Create(IBundleBlockDecoder? oodle = null)
        => new(PluginId, PluginDisplayName,
            [new HsrBlockContainerHandler(oodle)],
            new HsrSerializedFilePolicy("hoyo.hsr.cbt2.serialized"),
            hintProvider: HsrCbt2Plugins.HintProvider,
            typePlugins: HsrCbt2Plugins.TypePlugins);
}
