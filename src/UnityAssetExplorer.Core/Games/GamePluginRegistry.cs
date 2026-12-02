using UnityAssetExplorer.Core.Formats.Container.Bundle;
using UnityAssetExplorer.Core.Games.Arknights;
using UnityAssetExplorer.Core.Games.AzurePromilia;
using UnityAssetExplorer.Core.Games.Bh3;
using UnityAssetExplorer.Core.Games.Genshin;
using UnityAssetExplorer.Core.Games.Guilongchao;
using UnityAssetExplorer.Core.Games.Hsr;
using UnityAssetExplorer.Core.Games.PetitPlanet;
using UnityAssetExplorer.Core.Games.Standard;
using UnityAssetExplorer.Core.Games.UnityCn;
using UnityAssetExplorer.Core.Games.UnityFsFakeHeader;
using UnityAssetExplorer.Core.Games.Zzz;

namespace UnityAssetExplorer.Core.Games;

/// <summary>Description a host can show without constructing a plugin or loading native code.</summary>
/// <param name="RequiresUnityCnKey">
/// The plugin opens UnityCN containers and therefore needs a host-selected key before loading.
/// </param>
/// <param name="FixedUnityVersion">
/// Exact Unity version the plugin requires; a host must show it and disable version editing.
/// </param>
public sealed record GamePluginDescriptor(string Id, string DisplayName, bool RequiresUnityCnKey = false,
    string? FixedUnityVersion = null);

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
        new(UnityFsFakeHeaderPlugin.PluginId, UnityFsFakeHeaderPlugin.PluginDisplayName),
        new(UnityCnPlugin.PluginId, UnityCnPlugin.PluginDisplayName, RequiresUnityCnKey: true),
        new(GenshinLivePlugin.PluginId, GenshinLivePlugin.PluginDisplayName),
        new(PetitPlanetPlugin.PluginId, PetitPlanetPlugin.PluginDisplayName),
        new(HonkaiStarRailPlugin.PluginId, HonkaiStarRailPlugin.PluginDisplayName),
        new(HonkaiStarRailCbt2Plugin.PluginId, HonkaiStarRailCbt2Plugin.PluginDisplayName),
        new(HonkaiImpact3rdPlugin.PluginId, HonkaiImpact3rdPlugin.PluginDisplayName),
        new(ArknightsEndfieldPlugin.PluginId, ArknightsEndfieldPlugin.PluginDisplayName),
        new(ArknightsPlugin.PluginId, ArknightsPlugin.PluginDisplayName),
        new(ZenlessZoneZeroPlugin.PluginId, ZenlessZoneZeroPlugin.PluginDisplayName),
        new(AzurePromiliaPlugin.PluginId, AzurePromiliaPlugin.PluginDisplayName,
            FixedUnityVersion: AzurePromiliaPlugin.StrippedUnityVersion),
        new(GuilongchaoPlugin.PluginId, GuilongchaoPlugin.PluginDisplayName),
    });

    /// <summary>True when <paramref name="id"/> names an implemented plugin, without constructing it.</summary>
    public static bool IsImplemented(string id)
    {
        foreach (var descriptor in Descriptors)
        {
            if (string.Equals(descriptor.Id, id, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>True when the selected plugin needs a host-provided UnityCN key before it can load.</summary>
    public static bool RequiresUnityCnKey(string id)
    {
        foreach (var descriptor in Descriptors)
        {
            if (string.Equals(descriptor.Id, id, StringComparison.Ordinal))
            {
                return descriptor.RequiresUnityCnKey;
            }
        }

        return false;
    }

    /// <summary>Exact Unity version required by a plugin, or null when the host may override it.</summary>
    public static string? FixedUnityVersion(string id)
    {
        foreach (var descriptor in Descriptors)
        {
            if (string.Equals(descriptor.Id, id, StringComparison.Ordinal))
            {
                return descriptor.FixedUnityVersion;
            }
        }

        return null;
    }

    public static GamePlugin Resolve(string id, IBundleBlockDecoder? oodle = null,
        ReadOnlySpan<byte> unityCnKey = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        return id switch
        {
            UnityStandardPlugin.PluginId => UnityStandardPlugin.Instance,
            UnityFsFakeHeaderPlugin.PluginId => UnityFsFakeHeaderPlugin.Instance,
            UnityCnPlugin.PluginId => UnityCnPlugin.Create(unityCnKey),
            GenshinLivePlugin.PluginId => GenshinLivePlugin.Create(oodle),
            PetitPlanetPlugin.PluginId => PetitPlanetPlugin.Create(),
            HonkaiStarRailPlugin.PluginId => HonkaiStarRailPlugin.Create(oodle),
            HonkaiStarRailCbt2Plugin.PluginId => HonkaiStarRailCbt2Plugin.Create(oodle),
            HonkaiImpact3rdPlugin.PluginId => HonkaiImpact3rdPlugin.Create(),
            ArknightsEndfieldPlugin.PluginId => ArknightsEndfieldPlugin.Create(),
            ArknightsPlugin.PluginId => ArknightsPlugin.Create(),
            ZenlessZoneZeroPlugin.PluginId => ZenlessZoneZeroPlugin.Create(oodle),
            AzurePromiliaPlugin.PluginId => AzurePromiliaPlugin.Create(),
            GuilongchaoPlugin.PluginId => GuilongchaoPlugin.Create(),
            _ => throw new ArgumentException($"Unknown or unimplemented game plugin '{id}'.", nameof(id)),
        };
    }
}
