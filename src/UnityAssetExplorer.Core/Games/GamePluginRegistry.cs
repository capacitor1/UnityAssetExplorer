using UnityAssetExplorer.Core.Formats.Container.Bundle;
using UnityAssetExplorer.Core.Games.Arknights;
using UnityAssetExplorer.Core.Games.AzurePromilia;
using UnityAssetExplorer.Core.Games.Genshin;
using UnityAssetExplorer.Core.Games.Hsr;
using UnityAssetExplorer.Core.Games.Standard;
using UnityAssetExplorer.Core.Games.Zzz;

namespace UnityAssetExplorer.Core.Games;

/// <summary>Description a host can show without constructing a plugin or loading native code.</summary>
public sealed record GamePluginDescriptor(string Id, string DisplayName);

/// <summary>Only implemented plugins are selectable. Selection is explicit and never changed after a failed parse.</summary>
public static class GamePluginRegistry
{
    /// <summary>
    /// Every plugin the current build implements, in display order. The host must resolve an
    /// entry explicitly; the list itself never selects a plugin or loads Oodle.
    /// </summary>
    public static IReadOnlyList<GamePluginDescriptor> Descriptors { get; } = Array.AsReadOnly(new GamePluginDescriptor[]
    {
        new(UnityStandardPlugin.Instance.Id, UnityStandardPlugin.Instance.DisplayName),
        new(GenshinLivePlugin.PluginId, GenshinLivePlugin.PluginDisplayName),
        new(HonkaiStarRailPlugin.PluginId, HonkaiStarRailPlugin.PluginDisplayName),
        new(ArknightsEndfieldPlugin.PluginId, ArknightsEndfieldPlugin.PluginDisplayName),
        new(ZenlessZoneZeroPlugin.PluginId, ZenlessZoneZeroPlugin.PluginDisplayName),
        new(AzurePromiliaPlugin.PluginId, AzurePromiliaPlugin.PluginDisplayName),
    });

    public static GamePlugin Resolve(string id, IBundleBlockDecoder? oodle = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        return id switch
        {
            UnityStandardPlugin.PluginId => UnityStandardPlugin.Instance,
            GenshinLivePlugin.PluginId => GenshinLivePlugin.Create(oodle),
            HonkaiStarRailPlugin.PluginId => HonkaiStarRailPlugin.Create(oodle),
            ArknightsEndfieldPlugin.PluginId => ArknightsEndfieldPlugin.Create(),
            ZenlessZoneZeroPlugin.PluginId => ZenlessZoneZeroPlugin.Create(oodle),
            AzurePromiliaPlugin.PluginId => AzurePromiliaPlugin.Create(),
            _ => throw new ArgumentException($"Unknown or unimplemented game plugin '{id}'.", nameof(id)),
        };
    }
}
