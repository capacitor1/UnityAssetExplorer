using UnityAssetExplorer.Core.Formats.Container;
using UnityAssetExplorer.Core.Formats.Container.Bundle;
using UnityAssetExplorer.Core.Formats.Detection;
using UnityAssetExplorer.Core.IO;

namespace UnityAssetExplorer.Core.Formats.Container.Web;

/// <summary>
/// Standard <c>UnityWebData1.0</c> container (the payload of a WebGL <c>.data</c> file, usually
/// behind one gzip layer). Node data stays in the input source; only the header table is parsed.
/// A file may concatenate several blocks, so <see cref="InputLength"/> stops at the first block's
/// end and the session hands the remainder back to this handler.
/// </summary>
public sealed class UnityWebDataContainerHandler : IContainerHandler
{
    public string Name => "unitywebdata.standard";

    public bool CanOpen(IRandomAccessSource source) => FileProbe.Detect(source) == FileKind.UnityWebData;

    public IAssetContainer Open(IRandomAccessSource source, ContainerReadContext context,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(context);

        var layout = UnityWebDataLayout.Read(source, cancellationToken);
        context.Trace(new(Name, source.Name, source.Length, layout.Length,
            Detail: $"files={layout.Entries.Length}, headerEnd=0x{layout.HeaderEnd:X}"));
        return new UnityWebDataContainer(source, layout);
    }

    private sealed class UnityWebDataContainer(IRandomAccessSource source, UnityWebDataLayout layout)
        : IAssetContainer
    {
        private readonly BundleNode[] _nodes = BuildNodes(layout);

        public long InputLength => layout.Length;

        public IReadOnlyList<BundleNode> Nodes => _nodes;

        public IRandomAccessSource OpenNode(int index)
        {
            var node = _nodes[index];
            return source.Slice(node.Offset, node.Size, node.Path);
        }

        public void Dispose()
        {
            // Node views are non-owning slices; the session owns the root source.
        }

        private static BundleNode[] BuildNodes(UnityWebDataLayout layout)
        {
            var nodes = new BundleNode[layout.Entries.Length];
            for (var index = 0; index < nodes.Length; index++)
            {
                var entry = layout.Entries[index];
                nodes[index] = new BundleNode(entry.Offset, entry.Size, 0, entry.Path);
            }

            return nodes;
        }
    }
}
