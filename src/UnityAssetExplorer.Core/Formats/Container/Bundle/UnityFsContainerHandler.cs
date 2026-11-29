using UnityAssetExplorer.Core.Formats.Detection;
using UnityAssetExplorer.Core.IO;

namespace UnityAssetExplorer.Core.Formats.Container.Bundle;

/// <summary>The standard container path remains available independently of custom profiles.</summary>
public sealed class UnityFsContainerHandler : IContainerHandler
{
    public string Name => "unityfs.standard";
    public bool CanOpen(IRandomAccessSource source) => FileProbe.Detect(source) == FileKind.UnityFsBundle;
    public IAssetContainer Open(IRandomAccessSource source, ContainerReadContext context,
        CancellationToken cancellationToken = default)
    {
        var bundle = UnityFsBundle.Open(source, context.Cache, context.Diagnostics,
            unityCn: null, cancellationToken: cancellationToken);        context.Trace(new(Name, source.Name, source.Length, bundle.Source.Length,
            Detail: $"blocks={bundle.Blocks.Count}, nodes={bundle.Nodes.Count}"));
        return bundle;
    }
}
