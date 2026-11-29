using UnityAssetExplorer.Core.Formats.Container.Bundle;
using UnityAssetExplorer.Core.Formats.Container.Gzip;
using UnityAssetExplorer.Core.Formats.Container.Web;

namespace UnityAssetExplorer.Core.Games.Standard;

/// <summary>Default plugin; loading private containers always requires an explicit different plugin.</summary>
public static class UnityStandardPlugin
{
    public const string PluginId = "unity.standard";
    public static GamePlugin Instance { get; } = new(PluginId, "Unity (Standard)",
        [new GzipContainerHandler(), new UnityWebDataContainerHandler(), new UnityFsContainerHandler()]);
}
