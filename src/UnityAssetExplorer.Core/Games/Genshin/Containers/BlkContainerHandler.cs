// Legacy GI Live blk container: AnimeStudio/Crypto/BlkUtils.cs + AssetsManager.LoadBlockFile (MIT).
using UnityAssetExplorer.Core.Formats.Container;
using UnityAssetExplorer.Core.Formats.Container.Bundle;
using UnityAssetExplorer.Core.IO;

namespace UnityAssetExplorer.Core.Games.Genshin.Containers;

/// <summary>
/// Legacy GI Live <c>blk</c> outer container. The whole file is one XOR-transformed stream that
/// starts with an <c>mhy0</c>/<c>mhy1</c> payload; the following Mhy handler owns the inner table.
/// </summary>
public sealed class BlkContainerHandler : IContainerHandler
{
    public string Name => "gi-live.legacy-blk";

    public bool CanOpen(IRandomAccessSource source) => BlkLegacyLayoutReader.HasSignature(source);

    public IAssetContainer Open(IRandomAccessSource source, ContainerReadContext context,
        CancellationToken cancellationToken = default)
    {
        var layout = BlkLegacyLayoutReader.Read(source, cancellationToken);
        context.Trace(new(Name + ".header", source.Name, 0, layout.DataOffset,
            Detail: $"keySize={layout.KeySize}, seedSize={layout.SeedSize}, xorPad={layout.XorPad.Length}"));
        var innerLength = source.Length - layout.DataOffset;
        if (innerLength <= 0) throw new InvalidDataException("Legacy GI Live blk has no payload after its header.");
        var inner = source.Slice(layout.DataOffset, innerLength, source.Name + "[blk-payload]");
        var decrypted = new XorPadSource(inner, layout.XorPad);
        context.Trace(new(Name + ".payload", source.Name, layout.DataOffset, innerLength,
            Detail: "repeating MT19937-64 XOR pad"));
        return new BlkContainer(source.Length, decrypted);
    }

    private sealed class BlkContainer(long inputLength, IRandomAccessSource payload) : IAssetContainer
    {
        private readonly BundleNode[] _nodes = [new(0, payload.Length, 0, "mhy")];
        public long InputLength => inputLength;
        public IReadOnlyList<BundleNode> Nodes => _nodes;
        public IRandomAccessSource OpenNode(int index) => payload.Slice(_nodes[index].Offset, _nodes[index].Size, _nodes[index].Path);
        public void Dispose() => payload.Dispose();
    }
}

