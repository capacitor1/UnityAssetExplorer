using UnityAssetExplorer.Core.Assets.Common;
using UnityAssetExplorer.Core.Formats.Container.Bundle;
using UnityAssetExplorer.Core.Games.Genshin.Containers;
using UnityAssetExplorer.Core.Games.Genshin.Assets;
using UnityAssetExplorer.Core.Games.Hoyoverse.Assets;

namespace UnityAssetExplorer.Core.Games.Genshin;

/// <summary>Only the selected GI Live protocols are registered; no implicit game guessing in core readers.</summary>
public static class GenshinLivePlugin
{
    public const string PluginId = "hoyo.gi.live";
    public const string PluginDisplayName = "Genshin Impact";

    public static GamePlugin Create(IBundleBlockDecoder? oodle = null)
        => new(PluginId, PluginDisplayName,
            [new BlkContainerHandler(), new MhyContainerHandler(oodle), new Blb3ContainerHandler(oodle),
                new UnityFsContainerHandler()],
            new GenshinSerializedFilePolicy(), new AssetHints(new Dictionary<string, bool>
            {
                ["shader.uncompressedBlob"] = true,
                ["shader.blobDataBlocksAfterSentinel"] = true,
            }), new GenshinAssetHintProvider(), exporters: [new MiHoYoBinDataExporter()],
            catalogEnrichers: [new HoyoIndexObjectEnricher(GenshinSerializedFilePolicy.IndexObjectClassId,
                IndexObjectNameFormat.AlignedString)],
            previews: [new MiHoYoBinDataPreview()],
            inlineTextProviders: [new GenshinInlineAssetTextProvider()]);
}
