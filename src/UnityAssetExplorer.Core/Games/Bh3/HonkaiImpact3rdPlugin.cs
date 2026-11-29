using UnityAssetExplorer.Core.Formats.Container.Bundle;
using UnityAssetExplorer.Core.Games.Bh3.Containers;

namespace UnityAssetExplorer.Core.Games.Bh3;

/// <summary>Explicitly selected Honkai Impact 3rd host composition.</summary>
public static class HonkaiImpact3rdPlugin
{
    public const string PluginId = "hoyo.bh3";
    public const string PluginDisplayName = "Honkai Impact 3rd";

    public static GamePlugin Create()
        => new(PluginId, PluginDisplayName,
            [new Bh3BundleHandler(), new UnityFsContainerHandler()],
            hintProvider: new Bh3AssetHintProvider());
}
