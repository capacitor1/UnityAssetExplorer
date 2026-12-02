// Petit Planet block decoding: AnimeStudio/HygFile.cs (MIT), rewritten for lazy sources and VFS.
using UnityAssetExplorer.Core.Diagnostics;
using UnityAssetExplorer.Core.Formats.Container;
using UnityAssetExplorer.Core.Formats.Container.Bundle;
using UnityAssetExplorer.Core.Games.PetitPlanet.Crypto;
using UnityAssetExplorer.Core.IO;
using UnityAssetExplorer.Core.IO.Cache;

namespace UnityAssetExplorer.Core.Games.PetitPlanet.Containers;

/// <summary>
/// Petit Planet encrypted blocks. An input may concatenate many units; each unit carries its own
/// big-endian tables and decrypts to one or more CAB nodes, which the session probes normally.
/// </summary>
public sealed class PetitPlanetBundleHandler : IContainerHandler, IConcatenatedContainerHandler
{
    public string Name => "hoyo.petitplanet.bundle";

    public bool CanOpen(IRandomAccessSource source)
        => PetitPlanetBundleLayoutReader.HasSignature(source) &&
           source.Length >= PetitPlanetBundleLayoutReader.MinimumHeaderBytes;

    public bool TryGetUnitLength(IRandomAccessSource source, out long length)
        => PetitPlanetBundleLayoutReader.TryGetUnitLength(source, out length);

    public IAssetContainer Open(IRandomAccessSource source, ContainerReadContext context,
        CancellationToken cancellationToken = default)
    {
        var layout = PetitPlanetBundleLayoutReader.Read(source, cancellationToken);
        var decodedLength = SumDecodedSizes(layout.Blocks);
        context.Trace(new(Name + ".table", source.Name, layout.DataOffset, layout.Size,
            Detail: $"blocks={layout.Blocks.Length}, nodes={layout.Nodes.Length}, " +
                $"decoded=0x{decodedLength:X}"));

        using var output = new RoutedCacheStream(context.Cache, "petitplanet-bundle",
            expectedLength: decodedLength, cancellationToken: cancellationToken);
        var (compressedBuffer, decodedBuffer) = AllocateBlockBuffers(layout.Blocks);
        long position = layout.DataOffset;
        foreach (var block in layout.Blocks)
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var input = source.Slice(position, block.CompressedSize, source.Name + "[block]");
            position = checked(position + block.CompressedSize);
            DecodeBlock(block, input, output, compressedBuffer, decodedBuffer, cancellationToken);
        }

        if (output.Length != decodedLength)
            throw new InvalidDataException(
                $"Petit Planet blocks decoded {output.Length} bytes, expected {decodedLength}.");
        var decoded = output.Complete();
        return new PetitPlanetBundle(layout, decoded);
    }

    private static long SumDecodedSizes(ReadOnlySpan<PetitPlanetBlock> blocks)
    {
        long total = 0;
        try
        {
            foreach (var block in blocks) total = checked(total + block.UncompressedSize);
            return total;
        }
        catch (OverflowException ex)
        {
            throw new InvalidDataException("Petit Planet decoded total exceeds Int64.", ex);
        }
    }

    /// <summary>Buffers are reused across one unit; blocks above the CLR limit use the streaming path.</summary>
    private static (byte[]? Compressed, byte[]? Decoded) AllocateBlockBuffers(
        ReadOnlySpan<PetitPlanetBlock> blocks)
    {
        long maxCompressed = 0;
        long maxDecoded = 0;
        foreach (var block in blocks)
        {
            if (block.Flags == 0) continue;
            maxCompressed = Math.Max(maxCompressed, block.CompressedSize);
            maxDecoded = Math.Max(maxDecoded, block.UncompressedSize);
        }

        var compressed = maxCompressed > 0 && maxCompressed <= Array.MaxLength
            ? new byte[(int)maxCompressed]
            : null;
        var decoded = maxDecoded > 0 && maxDecoded <= Array.MaxLength
            ? new byte[(int)maxDecoded]
            : null;
        return (compressed, decoded);
    }

    private static void DecodeBlock(PetitPlanetBlock block, IRandomAccessSource input, Stream output,
        byte[]? compressedBuffer, byte[]? decodedBuffer, CancellationToken cancellationToken)
    {
        switch (block.Flags)
        {
            case 0:
                if (block.CompressedSize != block.UncompressedSize)
                    throw new InvalidDataException("Petit Planet uncompressed block sizes differ.");
                input.CopyTo(output, cancellationToken);
                return;

            case 2:
            case 3:
                DecodeLz4(input, output, block.CompressedSize, block.UncompressedSize,
                    compressedBuffer, decodedBuffer, cancellationToken);
                return;

            case 5:
                DecodeEncryptedLz4(input, output, block, compressedBuffer, decodedBuffer,
                    cancellationToken);
                return;

            default:
                throw new NotSupportedException(
                    $"Petit Planet block compression flag {block.Flags} is not supported.");
        }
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
                    $"Petit Planet LZ4 block wrote {written} bytes, expected {decoded.Length}.");
            }

            cancellationToken.ThrowIfCancellationRequested();
            output.Write(decoded);
            return;
        }

        Lz4StreamDecoder.Decompress(input, output, uncompressedSize, cancellationToken);
    }

    private static void DecodeEncryptedLz4(IRandomAccessSource input, Stream output,
        PetitPlanetBlock block, byte[]? compressedBuffer, byte[]? decodedBuffer,
        CancellationToken cancellationToken)
    {
        if (block.CompressedSize > Array.MaxLength)
        {
            throw new SystemCapacityException(
                $"Petit Planet encrypted block is {block.CompressedSize} bytes; the CLR array limit is {Array.MaxLength}.");
        }

        var compressedLength = (int)block.CompressedSize;
        if (block.UncompressedSize > Array.MaxLength)
        {
            // A block whose decoded size exceeds the CLR array limit streams through an owned
            // copy of the decrypted bytes; encryption is in place and cannot be streamed.
            var owned = new byte[compressedLength];
            input.ReadExactly(0, owned);
            PetitPlanetCipher.Decrypt(owned, block.CompressedSize, block.UncompressedSize,
                keysAreScrambled: false);
            using var source = new MemorySource(owned, compressedLength, "petitplanet-block");
            Lz4StreamDecoder.Decompress(source, output, block.UncompressedSize, cancellationToken);
            return;
        }

        var compressed = compressedBuffer is not null && compressedBuffer.Length >= compressedLength
            ? compressedBuffer
            : new byte[compressedLength];
        var compressedSpan = compressed.AsSpan(0, compressedLength);
        input.ReadExactly(0, compressedSpan);
        PetitPlanetCipher.Decrypt(compressedSpan, block.CompressedSize, block.UncompressedSize,
            keysAreScrambled: false);

        var decodedLength = (int)block.UncompressedSize;
        var decoded = decodedBuffer is not null && decodedBuffer.Length >= decodedLength
            ? decodedBuffer
            : new byte[decodedLength];
        var decodedSpan = decoded.AsSpan(0, decodedLength);
        var written = Lz4BlockDecoder.Decompress(compressedSpan, decodedSpan);
        if (written != decodedLength)
        {
            throw new InvalidDataException(
                $"Petit Planet encrypted LZ4 block wrote {written} bytes, expected {decodedLength}.");
        }

        cancellationToken.ThrowIfCancellationRequested();
        output.Write(decodedSpan);
    }

    private sealed class PetitPlanetBundle(PetitPlanetLayout layout, IRandomAccessSource source) : IAssetContainer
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
