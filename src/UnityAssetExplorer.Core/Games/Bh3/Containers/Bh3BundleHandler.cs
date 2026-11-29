using UnityAssetExplorer.Core.Diagnostics;
using UnityAssetExplorer.Core.Formats.Container;
using UnityAssetExplorer.Core.Formats.Container.Bundle;
using UnityAssetExplorer.Core.Games.Bh3.Crypto;
using UnityAssetExplorer.Core.IO;
using UnityAssetExplorer.Core.IO.Cache;

namespace UnityAssetExplorer.Core.Games.Bh3.Containers;

/// <summary>
/// Honkai Impact 3rd encrypted UnityFS units. The file is a concatenation of independent units;
/// each unit has an XORShift128-encrypted numeric header, a standard blocks-info table, and
/// LZ4/LZ4HC/LZ4+Mr0k or uncompressed data blocks.
/// </summary>
public sealed class Bh3BundleHandler : IContainerHandler, IConcatenatedContainerHandler
{
    public string Name => "hoyo.bh3.unityfs";

    public bool CanOpen(IRandomAccessSource source)
        => Bh3BundleLayoutReader.TryGetUnitLength(source, out var length) &&
           length > 0 && length <= source.Length;

    public bool TryGetUnitLength(IRandomAccessSource source, out long length)
        => Bh3BundleLayoutReader.TryGetUnitLength(source, out length);

    public IAssetContainer Open(IRandomAccessSource source, ContainerReadContext context,
        CancellationToken cancellationToken = default)
    {
        var layout = Bh3BundleLayoutReader.Read(source, cancellationToken);
        var totalLength = SumDeclaredSizes(layout.Blocks);
        context.Trace(new(Name + ".header", source.Name, layout.Size, totalLength,
            Detail: $"flags=0x{layout.Flags:X}, blocks={layout.Blocks.Length}, nodes={layout.Nodes.Length}, " +
                $"data=0x{layout.DataOffset:X}"));

        using var output = new RoutedCacheStream(context.Cache, "bh3-bundle",
            expectedLength: totalLength, cancellationToken: cancellationToken);
        var mr0k = new Bh3Mr0kCipher();
        var (compressedBuffer, decodedBuffer) = AllocateBlockBuffers(layout.Blocks);
        long position = layout.DataOffset;
        foreach (var block in layout.Blocks)
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var input = source.Slice(position, block.CompressedSize, source.Name + "[block]");
            position = checked(position + block.CompressedSize);
            DecodeBlock(block, input, output, mr0k, compressedBuffer, decodedBuffer, cancellationToken);
        }

        if (output.Length != totalLength)
        {
            throw new InvalidDataException(
                $"BH3 bundle decoded {output.Length} bytes, expected {totalLength}.");
        }

        var decoded = output.Complete();
        context.Trace(new(Name + ".blocks", source.Name, layout.Size, totalLength,
            Detail: "BH3 blocks -> session RAM/VFS cache"));
        return new Bh3BundleContainer(layout, decoded);
    }

    private static long SumDeclaredSizes(ReadOnlySpan<Bh3BundleBlock> blocks)
    {
        long total = 0;
        try
        {
            foreach (var block in blocks) total = checked(total + block.UncompressedSize);
            return total;
        }
        catch (OverflowException ex)
        {
            throw new InvalidDataException("BH3 declared uncompressed total exceeds Int64.", ex);
        }
    }

    /// <summary>
    /// Block-local buffers are reused across one unit. A block that cannot fit a CLR array uses
    /// the streaming LZ4 path; an Mr0k block must be resident because it is decrypted in place.
    /// </summary>
    private static void DecodeBlock(Bh3BundleBlock block, IRandomAccessSource input, Stream output,
        Bh3Mr0kCipher mr0k, byte[]? compressedBuffer, byte[]? decodedBuffer,
        CancellationToken cancellationToken)
    {
        var compression = block.Compression;
        switch (compression)
        {
            case 0:
                if (block.CompressedSize != block.UncompressedSize)
                    throw new InvalidDataException("BH3 uncompressed block sizes differ.");
                input.CopyTo(output, cancellationToken);
                return;

            case 2:
            case 3:
                DecodeLz4(input, output, block.CompressedSize, block.UncompressedSize,
                    compressedBuffer, decodedBuffer, cancellationToken);
                return;

            case 1:
                LzmaBlockDecoder.Decompress(input, block.UncompressedSize, output, cancellationToken);
                return;

            case 5:
                if (HasMr0kMagic(input))
                {
                    DecodeMr0k(input, output, block, mr0k, compressedBuffer, decodedBuffer,
                        cancellationToken);
                    return;
                }

                // AnimeStudio falls through to Lz4HC when the flag is 5 but no tag exists.
                DecodeLz4(input, output, block.CompressedSize, block.UncompressedSize,
                    compressedBuffer, decodedBuffer, cancellationToken);
                return;

            default:
                throw new NotSupportedException($"BH3 block compression {compression} is not supported.");
        }
    }

    private static (byte[]? Compressed, byte[]? Decoded) AllocateBlockBuffers(
        ReadOnlySpan<Bh3BundleBlock> blocks)
    {
        long maxCompressed = 0;
        long maxDecoded = 0;
        foreach (var block in blocks)
        {
            if (block.Compression == 0) continue;
            maxCompressed = Math.Max(maxCompressed, block.CompressedSize);
            maxDecoded = Math.Max(maxDecoded, block.UncompressedSize);
        }

        // Arrays are allocated only for the largest block in this unit. Blocks above the CLR
        // array limit fall back to the streaming decoder instead of a policy refusal.
        var compressed = maxCompressed > 0 && maxCompressed <= Array.MaxLength
            ? new byte[(int)maxCompressed]
            : null;
        var decoded = maxDecoded > 0 && maxDecoded <= Array.MaxLength
            ? new byte[(int)maxDecoded]
            : null;
        return (compressed, decoded);
    }

    private static void DecodeLz4(IRandomAccessSource input, Stream output, uint compressedSize,
        uint uncompressedSize, byte[]? compressedBuffer, byte[]? decodedBuffer,
        CancellationToken cancellationToken)
    {
        if (compressedBuffer is not null && decodedBuffer is not null &&
            compressedSize <= compressedBuffer.Length && uncompressedSize <= decodedBuffer.Length)
        {
            var compressed = compressedBuffer.AsSpan(0, (int)compressedSize);
            var decoded = decodedBuffer.AsSpan(0, (int)uncompressedSize);
            input.ReadExactly(0, compressed);
            var written = Lz4BlockDecoder.Decompress(compressed, decoded);
            if (written != decoded.Length)
            {
                throw new InvalidDataException(
                    $"BH3 LZ4 block wrote {written} bytes, expected {decoded.Length}.");
            }

            cancellationToken.ThrowIfCancellationRequested();
            output.Write(decoded);
            return;
        }

        Lz4StreamDecoder.Decompress(input, output, uncompressedSize, cancellationToken);
    }

    private static void DecodeMr0k(IRandomAccessSource input, Stream output, Bh3BundleBlock block,
        Bh3Mr0kCipher mr0k, byte[]? compressedBuffer, byte[]? decodedBuffer,
        CancellationToken cancellationToken)
    {
        if (block.CompressedSize > Array.MaxLength)
        {
            throw new SystemCapacityException(
                $"BH3 Mr0k block is {block.CompressedSize} bytes; the CLR array limit is {Array.MaxLength}.");
        }

        var compressedLength = (int)block.CompressedSize;
        var compressed = compressedBuffer is not null && compressedBuffer.Length >= compressedLength
            ? compressedBuffer
            : new byte[compressedLength];
        var compressedSpan = compressed.AsSpan(0, compressedLength);
        input.ReadExactly(0, compressedSpan);
        var payloadOffset = mr0k.DecryptInPlace(compressedSpan);
        if (block.UncompressedSize <= Array.MaxLength)
        {
            var decodedLength = (int)block.UncompressedSize;
            var decoded = decodedBuffer is not null && decodedBuffer.Length >= decodedLength
                ? decodedBuffer
                : new byte[decodedLength];
            var decodedSpan = decoded.AsSpan(0, decodedLength);
            var written = Lz4BlockDecoder.Decompress(compressedSpan[payloadOffset..], decodedSpan);
            if (written != decodedLength)
            {
                throw new InvalidDataException(
                    $"BH3 Mr0k LZ4 block wrote {written} bytes, expected {decodedLength}.");
            }

            cancellationToken.ThrowIfCancellationRequested();
            output.Write(decodedSpan);
            return;
        }

        using var owner = new MemorySource(compressed, compressedLength, "bh3-mr0k");
        using var payload = owner.Slice(payloadOffset, compressedLength - payloadOffset);
        Lz4StreamDecoder.Decompress(payload, output, block.UncompressedSize, cancellationToken);
    }

    private static bool HasMr0kMagic(IRandomAccessSource input)
    {
        if (input.Length < 4) return false;
        Span<byte> magic = stackalloc byte[4];
        input.ReadExactly(0, magic);
        return magic.SequenceEqual("mr0k"u8);
    }

    private sealed class Bh3BundleContainer(Bh3BundleLayout layout, IRandomAccessSource source) : IAssetContainer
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
