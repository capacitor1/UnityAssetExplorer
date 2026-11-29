using UnityAssetExplorer.Core.Formats.Container;
using UnityAssetExplorer.Core.Formats.Container.Bundle;
using UnityAssetExplorer.Core.Formats.Detection;
using UnityAssetExplorer.Core.Games.Arknights.Compression;
using UnityAssetExplorer.Core.IO;

namespace UnityAssetExplorer.Core.Games.Arknights.Containers;

/// <summary>
/// Arknights uses a standard UnityFS header and blocks-info table; only the data-block compression
/// codes 4/5 are game-private. The codec owns those codes and the standard reader performs the
/// header, table, node and uncompressed-block work.
/// </summary>
public sealed class ArknightsBundleHandler : IContainerHandler
{
    public string Name => "enc.arknights.unityfs";

    public bool CanOpen(IRandomAccessSource source) => FileProbe.Detect(source) == FileKind.UnityFsBundle;

    public IAssetContainer Open(IRandomAccessSource source, ContainerReadContext context,
        CancellationToken cancellationToken = default)
    {
        var bundle = UnityFsBundle.Open(source, context.Cache, context.Diagnostics,
            privateBlocks: new ArknightsLz4BlockCodec(), cancellationToken: cancellationToken);
        context.Trace(new(Name, source.Name, source.Length, bundle.Source.Length,
            Detail: $"blocks={bundle.Blocks.Count}, nodes={bundle.Nodes.Count}"));
        return bundle;
    }
}
