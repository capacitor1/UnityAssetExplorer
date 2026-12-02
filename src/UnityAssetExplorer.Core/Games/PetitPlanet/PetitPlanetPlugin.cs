using UnityAssetExplorer.Core.Formats.Container.Bundle;
using UnityAssetExplorer.Core.Games.Hoyoverse.Assets;
using UnityAssetExplorer.Core.Games.PetitPlanet.Containers;

namespace UnityAssetExplorer.Core.Games.PetitPlanet;

/// <summary>Explicitly selected Petit Planet host composition.</summary>
public static class PetitPlanetPlugin
{
    public const string PluginId = "hoyo.petitplanet";
    public const string PluginDisplayName = "Petit Planet";

    public static GamePlugin Create()
        => new(PluginId, PluginDisplayName,
            [new PetitPlanetBundleHandler(), new UnityFsContainerHandler()],
            new PetitPlanetSerializedFilePolicy(), hintProvider: new PetitPlanetAssetHintProvider(),
            exporters: [new MiHoYoBinDataExporter()],
            catalogEnrichers: [new HoyoIndexObjectEnricher(PetitPlanetSerializedFilePolicy.IndexObjectClassId,
                IndexObjectNameFormat.HexUInt32)],
            previews: [new MiHoYoBinDataPreview()]);
}
