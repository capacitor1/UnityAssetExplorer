using UnityAssetExplorer.Core.Formats.Container.Bundle;

namespace UnityAssetExplorer.Core.Games.Standard;

/// <summary>Default plugin; loading private containers always requires an explicit different plugin.</summary>
public static class UnityStandardPlugin
{
    public const string PluginId = "unity.standard";
    public static GamePlugin Instance { get; } = new(PluginId, "Unity (Standard)", [new UnityFsContainerHandler()]);
}
