// mhynewec block table/decoding: AnimeStudio/MhyFile.cs (MIT). See THIRD-PARTY-NOTICES.md.
using UnityAssetExplorer.Core.Diagnostics;
using UnityAssetExplorer.Core.Formats.Container;
using UnityAssetExplorer.Core.Formats.Container.Bundle;
using UnityAssetExplorer.Core.IO;
using UnityAssetExplorer.Core.IO.Cache;

namespace UnityAssetExplorer.Core.Games.Zzz.Containers;

/// <summary>
/// Zenless Zone Zero's concatenated <c>mhy0</c>/<c>mhy1</c> bundles. Each instance reports
/// its exact consumed length so the session can hand the remainder to the same handler.
/// </summary>
public sealed class ZzzMhyContainerHandler(IBundleBlockDecoder? oodle = null) : IContainerHandler
{
    public string Name => "hoyo.zzz.mhy";

    public bool CanOpen(IRandomAccessSource source) => ZzzMhyLayoutReader.HasSignature(source);

    public IAssetContainer Open(IRandomAccessSource source, ContainerReadContext context,
        CancellationToken cancellationToken = default)
    {
        var layout = ZzzMhyLayoutReader.Read(source, oodle, cancellationToken);
        var outputLength = SumDeclaredSizes(layout.Blocks);
        context.Trace(new(Name + ".table", source.Name, layout.DataOffset, layout.InputLength,
            Detail: $"{layout.Signature}, oodle={layout.IsOodle}, blocks={layout.Blocks.Length}, nodes={layout.Nodes.Length}"));

        using var output = new RoutedCacheStream(context.Cache, "zzz-mhy", expectedLength: outputLength, cancellationToken: cancellationToken);
        var compressedOffset = layout.DataOffset;
        foreach (var block in layout.Blocks)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (block.CompressedSize < layout.BlockPrefixSize)
                throw new InvalidDataException("ZZZ mhy block is shorter than its descramble prefix.");
            if (block.CompressedSize > source.Length - compressedOffset)
                throw new InvalidDataException("ZZZ mhy block range is outside the source.");
            var raw = source.Slice(compressedOffset, block.CompressedSize);
            var prefixLength = (int)Math.Min(block.CompressedSize, layout.BlockScrambleSize);
            var prefix = new byte[prefixLength];
            raw.ReadExactly(0, prefix);
            ZzzMhyLayoutReader.Descramble(prefix, prefixLength, 8, cancellationToken);
            using var input = new PrefixOverlaySource(raw, prefix);
            var payload = new SourceSlice(input, layout.BlockPrefixSize,
                input.Length - layout.BlockPrefixSize);
            var before = output.Position;
            if (layout.IsOodle)
            {
                if (oodle is null)
                {
                    context.Diagnostics.Add(new(DiagnosticSeverity.Error,
                        "ZZZ mhy blocks require an Oodle decoder; no provider was registered.",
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
                throw new InvalidDataException("ZZZ mhy decoder did not write the declared block length.");
            compressedOffset += block.CompressedSize;
        }

        if (output.Length != outputLength)
            throw new InvalidDataException("ZZZ mhy decoded size differs from its block table.");
        var decoded = output.Complete();
        context.Trace(new(Name + ".blocks", source.Name, layout.DataOffset, outputLength,
            Detail: $"inputLength={layout.InputLength}, blocks={layout.Blocks.Length}, nodes={layout.Nodes.Length}"));
        return new ZzzMhyContainer(layout, decoded);
    }

    private static long SumDeclaredSizes(ReadOnlySpan<ZzzMhyBlock> blocks)
    {
        long total = 0;
        try
        {
            foreach (var block in blocks) total = checked(total + block.UncompressedSize);
            return total;
        }
        catch (OverflowException ex)
        {
            throw new InvalidDataException("ZZZ mhy declared uncompressed total exceeds Int64.", ex);
        }
    }

    private sealed class ZzzMhyContainer(ZzzMhyLayout layout, IRandomAccessSource source) : IAssetContainer
    {
        public long InputLength => layout.InputLength;
        public IReadOnlyList<BundleNode> Nodes { get; } = layout.Nodes
            .Select(static node => new BundleNode(node.Offset, node.Size, node.Flags, node.Path)).ToArray();
        public IRandomAccessSource OpenNode(int index) => source.Slice(layout.Nodes[index].Offset,
            layout.Nodes[index].Size, layout.Nodes[index].Path);
        public void Dispose() => source.Dispose();
    }
}



