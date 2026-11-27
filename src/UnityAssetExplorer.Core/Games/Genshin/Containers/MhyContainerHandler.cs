// Legacy GI Live mhy0/mhy1 container: AnimeStudio/MhyFile.cs (MIT), rewritten for lazy sources.
using UnityAssetExplorer.Core.Diagnostics;
using UnityAssetExplorer.Core.Formats.Container;
using UnityAssetExplorer.Core.Formats.Container.Bundle;
using UnityAssetExplorer.Core.IO;
using UnityAssetExplorer.Core.IO.Cache;

namespace UnityAssetExplorer.Core.Games.Genshin.Containers;

/// <summary>Mhy0/mhy1 table whose blocks decompress to serialized/resource file bytes.</summary>
public sealed class MhyContainerHandler(IBundleBlockDecoder? oodle = null) : IContainerHandler
{
    public string Name => "gi-live.legacy-mhy";

    public bool CanOpen(IRandomAccessSource source) => MhyLayoutReader.HasSignature(source);

    public IAssetContainer Open(IRandomAccessSource source, ContainerReadContext context,
        CancellationToken cancellationToken = default)
    {
        var layout = MhyLayoutReader.Read(source, oodle, cancellationToken);
        var outputLength = SumDeclaredSizes(layout.Blocks);
        context.Trace(new(Name + ".table", source.Name, layout.DataOffset, layout.InputLength,
            Detail: $"{layout.Signature}, oodle={layout.IsOodle}, blocks={layout.Blocks.Length}, nodes={layout.Nodes.Length}"));

        using var output = new RoutedCacheStream(context.Cache, "mhy", expectedLength: outputLength, cancellationToken: cancellationToken);
        var compressedOffset = layout.DataOffset;
        foreach (var block in layout.Blocks)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (block.CompressedSize < layout.BlockPrefixSize)
                throw new InvalidDataException("Mhy block is shorter than its descramble prefix.");
            var raw = source.Slice(compressedOffset, block.CompressedSize);
            var prefixLength = (int)Math.Min(block.CompressedSize, layout.BlockScrambleSize);
            var prefix = new byte[prefixLength];
            raw.ReadExactly(0, prefix);
            MhyLayoutReader.Descramble(prefix, prefixLength, 8);
            using var input = new PrefixOverlaySource(raw, prefix);

            var payload = new SourceSlice(input, layout.BlockPrefixSize,
                input.Length - layout.BlockPrefixSize);
            var before = output.Position;
            if (layout.IsOodle)
            {
                if (oodle is null)
                {
                    context.Diagnostics.Add(new(DiagnosticSeverity.Error,
                        "Legacy GI Live Mhy requires an Oodle decoder; no provider was registered.",
                        source.Name, compressedOffset));
                    throw new NotSupportedException("An Oodle decoder must be explicitly registered for this container.");
                }

                oodle.Decode(payload, output, block.UncompressedSize, cancellationToken);
            }
            else
            {
                ManagedBundleBlockDecoder.Decode(BundleCompression.Lz4, payload, output,
                    block.UncompressedSize, cancellationToken);
            }

            if (output.Position - before != block.UncompressedSize)
                throw new InvalidDataException("Mhy decoder did not write the declared block length.");
            compressedOffset += block.CompressedSize;
        }

        if (output.Length != outputLength)
            throw new InvalidDataException("Mhy decoded size differs from its block table.");
        var decoded = output.Complete();
        return new MhyContainer(layout, decoded);
    }

    /// <summary>One pass over the block table; a total that cannot fit Int64 is invalid input.</summary>
    private static long SumDeclaredSizes(ReadOnlySpan<MhyBlock> blocks)
    {
        long total = 0;
        try
        {
            foreach (var block in blocks) total = checked(total + block.UncompressedSize);
            return total;
        }
        catch (OverflowException ex)
        {
            throw new InvalidDataException("Mhy declared uncompressed total exceeds Int64.", ex);
        }
    }

    private sealed class MhyContainer(MhyLayout layout, IRandomAccessSource source) : IAssetContainer
    {
        public long InputLength => layout.InputLength;
        public IReadOnlyList<BundleNode> Nodes { get; } = layout.Nodes
            .Select(static node => new BundleNode(node.Offset, node.Size, node.Flags, node.Path)).ToArray();
        public IRandomAccessSource OpenNode(int index) => source.Slice(layout.Nodes[index].Offset,
            layout.Nodes[index].Size, layout.Nodes[index].Path);
        public void Dispose() => source.Dispose();
    }
}



