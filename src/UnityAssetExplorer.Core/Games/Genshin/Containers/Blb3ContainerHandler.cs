// Blb3 field/prefix semantics from AnimeStudio (MIT), rewritten for lazy 64-bit sources and cache ownership.
using UnityAssetExplorer.Core.Diagnostics;
using UnityAssetExplorer.Core.Formats.Container;
using UnityAssetExplorer.Core.Formats.Container.Bundle;
using UnityAssetExplorer.Core.Games.Genshin.Crypto;
using UnityAssetExplorer.Core.IO;
using UnityAssetExplorer.Core.IO.Cache;

namespace UnityAssetExplorer.Core.Games.Genshin.Containers;

/// <summary>GI Live's explicitly selected Blb3 path; private flags never enter the generic container reader.</summary>
public sealed class Blb3ContainerHandler(IBundleBlockDecoder? oodle = null) : IContainerHandler
{
    public string Name => "gi-live.blb3";
    public bool CanOpen(IRandomAccessSource source) => Blb3Layout.HasSignature(source);

    public IAssetContainer Open(IRandomAccessSource source, ContainerReadContext context,
        CancellationToken cancellationToken = default)
    {
        var layout = Blb3Layout.Read(source, cancellationToken);
        // The block table length is part of the format, not an application cap; oversized totals
        // are reported as invalid data instead of surfacing an OverflowException from LINQ.
        var decodedLength = SumDeclaredSizes(layout.Blocks);
        context.Trace(new(Name + ".metadata", source.Name, layout.Size, decodedLength,
            Detail: $"prefixVersion={layout.PrefixVersion}, compression={layout.Compression}, blocks={layout.Blocks.Length}, nodes={layout.Nodes.Length}, blobOffset={layout.BlobOffset}, blobSize={layout.BlobSize}"));
        using var output = new RoutedCacheStream(context.Cache, "blb3", expectedLength: decodedLength, cancellationToken: cancellationToken);
        var cipher = new Blb3PrefixTransform(layout.Seed);
        foreach (var block in layout.Blocks)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var input = source.Slice(layout.DataOffset + block.Offset, block.CompressedSize);
            var algorithm = block.Compression switch
            {
                0 => BundleCompression.None, 1 => BundleCompression.Lzma,
                2 => BundleCompression.Lz4, 3 => BundleCompression.Lz4Hc, 9 => BundleCompression.Oodle,
                _ => throw new NotSupportedException($"GI Live Blb3 compression {block.Compression} is not supported."),
            };
            // None is still encrypted; LZMA is not transformed in the reference protocol.
            if (algorithm is BundleCompression.None or BundleCompression.Lz4 or BundleCompression.Lz4Hc ||
                (algorithm == BundleCompression.Oodle && block.CompressedSize > 6)) input = cipher.Wrap(input);
            var before = output.Position;
            if (algorithm == BundleCompression.Oodle)
            {
                if (oodle is null)
                {
                    context.Diagnostics.Add(new(DiagnosticSeverity.Error, "GI Live Blb3 requires an Oodle decoder; no provider was registered.", source.Name,
                        layout.DataOffset + block.Offset));
                    throw new NotSupportedException("An Oodle decoder must be explicitly registered for this container.");
                }
                try { oodle.Decode(input, output, block.UncompressedSize, cancellationToken); }
                catch (NotSupportedException ex)
                {
                    context.Diagnostics.Add(new(DiagnosticSeverity.Error, ex.Message, source.Name, layout.DataOffset + block.Offset, Exception: ex));
                    throw;
                }
            }
            else ManagedBundleBlockDecoder.Decode(algorithm, input, output, block.UncompressedSize, cancellationToken);
            if (output.Position - before != block.UncompressedSize)
                throw new InvalidDataException("Blb3 decoder did not write the declared block length.");
        }
        if (output.Length != decodedLength) throw new InvalidDataException("Blb3 decoded size differs from its block table.");
        var decoded = output.Complete();
        context.Trace(new(Name + ".blocks", source.Name, layout.Size, decodedLength, Detail: "prefix transform -> block codec -> session RAM/VFS cache"));
        return new Blb3Container(layout, decoded);
    }

    /// <summary>One pass over the block table; a total that cannot fit Int64 is invalid input.</summary>
    private static long SumDeclaredSizes(ReadOnlySpan<Blb3Block> blocks)
    {
        long total = 0;
        try
        {
            foreach (var block in blocks) total = checked(total + block.UncompressedSize);
            return total;
        }
        catch (OverflowException ex)
        {
            throw new InvalidDataException("Blb3 declared uncompressed total exceeds Int64.", ex);
        }
    }

    private sealed class Blb3Container(Blb3Layout layout, IRandomAccessSource source) : IAssetContainer
    {
        public long InputLength => layout.Size;
        public IReadOnlyList<BundleNode> Nodes => layout.Nodes;
        public IRandomAccessSource OpenNode(int index) => source.Slice(layout.Nodes[index].Offset, layout.Nodes[index].Size, layout.Nodes[index].Path);
        public void Dispose() => source.Dispose();
    }
}



