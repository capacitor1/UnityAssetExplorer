using UnityAssetExplorer.Core.Assets.Common;
using UnityAssetExplorer.Core.Formats.Container.Bundle;
using UnityAssetExplorer.Core.Games.Zzz.Containers;

namespace UnityAssetExplorer.Core.Games.Zzz;

/// <summary>Explicitly selected Zenless Zone Zero host composition.</summary>
public static class ZenlessZoneZeroPlugin
{
    public const string PluginId = "hoyo.zzz";
    public const string PluginDisplayName = "Zenless Zone Zero";

    public static GamePlugin Create(IBundleBlockDecoder? oodle = null)
        => new(PluginId, PluginDisplayName,
            [new ZzzMhyContainerHandler(oodle)],
            hintProvider: HintProvider);

    internal static IAssetHintProvider HintProvider { get; } = new ZzzAssetHintProvider();
}
