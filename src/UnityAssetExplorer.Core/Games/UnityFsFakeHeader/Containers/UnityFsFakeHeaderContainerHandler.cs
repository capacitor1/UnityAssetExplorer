using UnityAssetExplorer.Core.Formats.Container;
using UnityAssetExplorer.Core.Formats.Container.Bundle;
using UnityAssetExplorer.Core.IO;

namespace UnityAssetExplorer.Core.Games.UnityFsFakeHeader.Containers;

/// <summary>
/// Finds the first <c>UnityFS</c> signature anywhere in the input and opens everything from that
/// offset as one standard <see cref="UnityFsBundle"/>. Bytes before the signature are skipped and
/// are not treated as another concatenated container.
/// </summary>
public sealed class UnityFsFakeHeaderContainerHandler : IContainerHandler
{
    public string Name => "unityfs.fakeheader";

    public bool CanOpen(IRandomAccessSource source) =>
        UnityFsSignatureScan.TryFindFirst(source, out _);

    public IAssetContainer Open(IRandomAccessSource source, ContainerReadContext context,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(context);

        if (!UnityFsSignatureScan.TryFindFirst(source, out var offset, cancellationToken))
        {
            throw new InvalidDataException(
                $"'{source.Name}' has no UnityFS signature; the fake-header container cannot open it.");
        }

        UnityFsBundle bundle;
        using (var view = source.Slice(offset, source.Length - offset, source.Name))
        {
            bundle = UnityFsBundle.Open(view, context.Cache, context.Diagnostics,
                unityCn: null, cancellationToken: cancellationToken);
        }

        context.Trace(new(Name, source.Name, source.Length, bundle.Source.Length, Offset: offset,
            Detail: $"prefix=0x{offset:X}, blocks={bundle.Blocks.Count}, nodes={bundle.Nodes.Count}"));
        return new FakeHeaderBundleContainer(bundle, offset + bundle.InputLength);
    }
}
