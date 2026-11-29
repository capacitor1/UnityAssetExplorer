// Block decoding mirrors AnimeStudio/BundleFile.cs (MIT): flags 5/6/7 are HSR private variants.
using UnityAssetExplorer.Core.Diagnostics;
using UnityAssetExplorer.Core.Formats.Container;
using UnityAssetExplorer.Core.Formats.Container.Bundle;
using UnityAssetExplorer.Core.Games.Hsr.Crypto;
using UnityAssetExplorer.Core.IO;
using UnityAssetExplorer.Core.IO.Cache;

namespace UnityAssetExplorer.Core.Games.Hsr.Containers;

/// <summary>Explicit HSR ENCR blocks. Registered only by the selected HSR plugin.</summary>
public sealed class HsrBlockContainerHandler(IBundleBlockDecoder? oodle = null) : IContainerHandler, IConcatenatedContainerHandler
{
    public string Name => "hoyo.hsr.block";

    public bool CanOpen(IRandomAccessSource source) => HsrBundleLayoutReader.HasEncrSignature(source);

    /// <summary>Reads only one ENCR size field so a concatenated .block can be split and expanded in parallel.</summary>
    public bool TryGetUnitLength(IRandomAccessSource source, out long length)
        => HsrBundleLayoutReader.TryGetUnitLength(source, out length);

    public IAssetContainer Open(IRandomAccessSource source, ContainerReadContext context,
        CancellationToken cancellationToken = default)
    {
        var layout = HsrBundleLayoutReader.Read(source, context.Cache, cancellationToken);
        var decodedLength = SumDeclaredSizes(layout.Blocks);
        context.Trace(new(Name + ".metadata", source.Name, layout.Size, decodedLength,
            Detail: $"flags=0x{layout.Flags:X}, blocks={layout.Blocks.Length}, nodes={layout.Nodes.Length}, " +
                $"data=0x{layout.DataOffset:X}"));
        if (layout.Nodes.Length == 0)
        {
            // A valid bundle can be metadata-only, but a zero-node table is also the signature of a
            // shifted blocks-info parse. Surface it instead of silently loading an empty file.
            context.Diagnostics.Add(new(DiagnosticSeverity.Warning,
                $"HSR bundle has {layout.Blocks.Length} blocks but no file nodes; the blocks-info node table may be malformed.",
                source.Name));
        }

        using var output = new RoutedCacheStream(context.Cache, "hsr-bundle",
            expectedLength: decodedLength, cancellationToken: cancellationToken);
        long position = layout.DataOffset;
        foreach (var block in layout.Blocks)
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var input = source.Slice(position, block.CompressedSize, source.Name + "[block]");
            position = checked(position + block.CompressedSize);
            DecodeBlock(block, input, output, context, source.Name, cancellationToken);
        }
        if (output.Length != decodedLength)
            throw new InvalidDataException("HSR bundle decoded size differs from its block table.");
        var decoded = output.Complete();
        context.Trace(new(Name + ".blocks", source.Name, layout.Size, decodedLength,
            Detail: "Mr0k/Oodle/LZ4 blocks -> session RAM/VFS cache"));
        return new HsrBundleContainer(layout, decoded);
    }

    /// <summary>One pass over the block table; a total that cannot fit Int64 is invalid input.</summary>
    private static long SumDeclaredSizes(ReadOnlySpan<HsrBundleBlock> blocks)
    {
        long total = 0;
        try
        {
            foreach (var block in blocks) total = checked(total + block.UncompressedSize);
            return total;
        }
        catch (OverflowException ex)
        {
            throw new InvalidDataException("HSR declared uncompressed total exceeds Int64.", ex);
        }
    }

    private void DecodeBlock(HsrBundleBlock block, IRandomAccessSource input, Stream output,
        ContainerReadContext context, string sourceName, CancellationToken cancellationToken)
    {
        var compression = block.Compression;
        var before = output.Position;
        switch (compression)
        {
            case 0: // None
                if (block.CompressedSize != block.UncompressedSize)
                    throw new InvalidDataException("HSR uncompressed block sizes differ.");
                input.CopyTo(output, cancellationToken);
                break;

            case 2: // LZ4
            case 3: // LZ4HC
                ManagedBundleBlockDecoder.Decode(BundleCompression.Lz4, input, output, block.UncompressedSize, cancellationToken);
                break;

            case 1: // LZMA
                ManagedBundleBlockDecoder.Decode(BundleCompression.Lzma, input, output, block.UncompressedSize, cancellationToken);
                break;

            case 5: // LZ4 with Mr0k
                DecodeManagedMr0k(block, input, output, BundleCompression.Lz4, context, sourceName, cancellationToken);
                break;

            case 6: // Oodle
            case 7: // Oodle with Mr0k
                DecodeOodle(block, input, output, compression == 7, context, sourceName, cancellationToken);
                break;

            default:
                throw new NotSupportedException($"HSR block compression {compression} is not supported.");
        }

        if (output.Position - before != block.UncompressedSize)
            throw new InvalidDataException("HSR block decoder did not write the declared length.");
    }

    private static void DecodeManagedMr0k(HsrBundleBlock block, IRandomAccessSource input, Stream output,
        BundleCompression algorithm, ContainerReadContext context, string sourceName, CancellationToken cancellationToken)
    {
        using var decrypted = DecryptMr0k(block, input, context, sourceName);
        if (decrypted is null)
        {
            ManagedBundleBlockDecoder.Decode(algorithm, input, output, block.UncompressedSize, cancellationToken);
            return;
        }
        ManagedBundleBlockDecoder.Decode(algorithm, decrypted, output, block.UncompressedSize, cancellationToken);
    }

    private void DecodeOodle(HsrBundleBlock block, IRandomAccessSource input, Stream output, bool mr0k,
        ContainerReadContext context, string sourceName, CancellationToken cancellationToken)
    {
        if (oodle is null)
        {
            context.Diagnostics.Add(new(DiagnosticSeverity.Error,
                "HSR ENCR blocks require an Oodle decoder; no provider was registered.", sourceName, Exception: null));
            throw new NotSupportedException("An Oodle decoder must be explicitly registered for this container.");
        }

        IRandomAccessSource oodleInput = input;
        using var decrypted = mr0k ? DecryptMr0k(block, input, context, sourceName) : null;
        if (decrypted is not null) oodleInput = decrypted;
        try
        {
            oodle.Decode(oodleInput, output, block.UncompressedSize, cancellationToken);
        }
        catch (NotSupportedException ex)
        {
            context.Diagnostics.Add(new(DiagnosticSeverity.Error, ex.Message, sourceName, Exception: ex));
            throw;
        }
    }

    /// <summary>
    /// Probes the 4-byte envelope tag before materializing the block, so blocks that are not
    /// Mr0k-wrapped are streamed once instead of being read into an array and discarded.
    /// </summary>
    private static Mr0kPayloadSource? DecryptMr0k(HsrBundleBlock block, IRandomAccessSource input,
        ContainerReadContext context, string sourceName)
    {
        if (block.CompressedSize < 4) return null;
        Span<byte> magic = stackalloc byte[4];
        input.ReadExactly(0, magic);
        if (!HsrMr0kCipher.HasMagic(magic)) return null;
        if (block.CompressedSize > Array.MaxLength)
            throw new InvalidDataException(
                $"HSR Mr0k block is {block.CompressedSize} bytes; the CLR array limit is {Array.MaxLength}.");
        var buffer = new byte[(int)block.CompressedSize];
        input.ReadExactly(0, buffer);
        var payload = new HsrMr0kCipher().DecryptInPlace(buffer);
        context.Trace(new("hoyo.hsr.mr0k", sourceName, 0, block.CompressedSize,
            Detail: "Mr0k block envelope decrypted"));
        return new Mr0kPayloadSource(buffer, payload, buffer.Length - payload, sourceName + "[mr0k-payload]");
    }

    /// <summary>A payload view that owns the decrypted array until the block decoder is done.</summary>
    private sealed class Mr0kPayloadSource : IRandomAccessSource
    {
        private readonly MemorySource _owner;
        private readonly IRandomAccessSource _view;

        internal Mr0kPayloadSource(byte[] buffer, int offset, int length, string name)
        {
            _owner = new MemorySource(buffer, buffer.Length, name);
            _view = _owner.Slice(offset, length, name);
        }

        public string Name => _view.Name;
        public long Length => _view.Length;
        public int Read(long offset, Span<byte> destination) => _view.Read(offset, destination);
        public ValueTask<int> ReadAsync(long offset, Memory<byte> destination, CancellationToken cancellationToken = default)
            => _view.ReadAsync(offset, destination, cancellationToken);
        public IRandomAccessSource Slice(long offset, long length, string? name = null) => _view.Slice(offset, length, name);
        public void Dispose() => _owner.Dispose();
    }

    private sealed class HsrBundleContainer(HsrBundleLayout layout, IRandomAccessSource source) : IAssetContainer
    {
        public long InputLength => layout.Size;
        public IReadOnlyList<BundleNode> Nodes => layout.Nodes;
        public IRandomAccessSource OpenNode(int index)
        {
            var node = layout.Nodes[index];
            return source.Slice(node.Offset, node.Size, node.Path);
        }
        public void Dispose() => source.Dispose();
    }
}



