// Petit Planet bundle table: AnimeStudio/HygFile.cs (MIT). See THIRD-PARTY-NOTICES.md.
using System.Buffers.Binary;
using UnityAssetExplorer.Core.Diagnostics;
using UnityAssetExplorer.Core.Formats.Container.Bundle;
using UnityAssetExplorer.Core.Games.PetitPlanet.Crypto;
using UnityAssetExplorer.Core.IO;
using UnityAssetExplorer.Core.IO.Buffers;

namespace UnityAssetExplorer.Core.Games.PetitPlanet.Containers;

/// <summary>One data block; <see cref="Flags"/> is used verbatim, without a UnityFS mask.</summary>
internal sealed record PetitPlanetBlock(ushort Flags, uint CompressedSize, uint UncompressedSize);

/// <summary>Parsed tables are 64-bit and only decoded bytes are materialized by the handler.</summary>
internal sealed record PetitPlanetLayout(long Size, long DataOffset, PetitPlanetBlock[] Blocks,
    BundleNode[] Nodes);

internal static class PetitPlanetBundleLayoutReader
{
    private static readonly byte[] Signature = [0xC3, 0x9C, 0xC3, 0xA3, 0xC3, 0x8A, 0x00];
    private const int PrefixBytes = 7 + 4 + 8 + 32;
    private const int BlocksInfoFixedPrefix = 16;

    /// <summary>Signature, keys and the encrypted 32-byte header; a shorter input cannot be a unit.</summary>
    internal const int MinimumHeaderBytes = PrefixBytes;

    internal static bool HasSignature(IRandomAccessSource source)
    {
        if (source.Length < Signature.Length) return false;
        Span<byte> signature = stackalloc byte[7];
        source.ReadExactly(0, signature);
        return signature.SequenceEqual(Signature);
    }

    /// <summary>Measures one concatenated unit from its encrypted header only.</summary>
    internal static bool TryGetUnitLength(IRandomAccessSource source, out long length)
    {
        length = 0;
        if (!HasSignature(source) || source.Length < PrefixBytes) return false;
        try
        {
            ReadHeader(source, out var header, out var blocksInfoOffset);
            var declared = BinaryPrimitives.ReadInt64LittleEndian(header);
            var compressedInfoSize = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(8));
            if (declared <= 0 || declared > source.Length || compressedInfoSize == 0 ||
                compressedInfoSize > declared - blocksInfoOffset)
            {
                return false;
            }

            length = declared;
            return true;
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or ArgumentException or
            OverflowException or NotSupportedException)
        {
            return false;
        }
    }

    internal static PetitPlanetLayout Read(IRandomAccessSource source, CancellationToken cancellationToken = default)
    {
        if (!HasSignature(source) || source.Length < PrefixBytes)
            throw new InvalidDataException("Petit Planet bundle header is truncated.");

        ReadHeader(source, out var header, out var blocksInfoOffset);
        var declaredSize = BinaryPrimitives.ReadInt64LittleEndian(header);
        var compressedInfoSize = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(8));
        var uncompressedInfoSize = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(12));
        if (declaredSize <= 0 || declaredSize > source.Length)
            throw new InvalidDataException(
                $"Petit Planet declared size {declaredSize} is outside the source length {source.Length}.");
        if (compressedInfoSize == 0 || compressedInfoSize > declaredSize - blocksInfoOffset)
            throw new InvalidDataException(
                $"Petit Planet blocks-info size {compressedInfoSize} is outside the declared bundle.");
        if (uncompressedInfoSize < BlocksInfoFixedPrefix + 4)
            throw new InvalidDataException(
                $"Petit Planet blocks-info output {uncompressedInfoSize} cannot contain its fixed header.");

        cancellationToken.ThrowIfCancellationRequested();
        var compressedInfo = new byte[ArrayCapacity.Length(compressedInfoSize)];
        source.ReadExactly(blocksInfoOffset, compressedInfo);
        PetitPlanetCipher.Decrypt(compressedInfo, compressedInfoSize, uncompressedInfoSize,
            keysAreScrambled: false);

        var decoded = new byte[ArrayCapacity.Length(uncompressedInfoSize)];
        var written = Lz4BlockDecoder.Decompress(compressedInfo, decoded);
        if (written != decoded.Length)
            throw new InvalidDataException(
                $"Petit Planet blocks-info decoder wrote {written} bytes, expected {decoded.Length}.");

        var cursor = new ByteCursor(decoded, ByteOrder.BigEndian);
        cursor.Skip(BlocksInfoFixedPrefix);
        var blockCount = cursor.ReadInt32();
        if (blockCount < 0 || blockCount > cursor.Remaining / 10)
            throw new InvalidDataException($"Petit Planet block count {blockCount} is invalid for its table.");
        var blocks = new PetitPlanetBlock[ArrayCapacity.Length(blockCount)];
        long decodedTotal = 0;
        long compressedTotal = 0;
        for (var i = 0; i < blocks.Length; i++)
        {
            if ((i & 1023) == 0) cancellationToken.ThrowIfCancellationRequested();
            var uncompressed = cursor.ReadUInt32();
            var compressed = cursor.ReadUInt32();
            var flags = cursor.ReadUInt16();
            blocks[i] = new(flags, compressed, uncompressed);
            try
            {
                decodedTotal = checked(decodedTotal + uncompressed);
                compressedTotal = checked(compressedTotal + compressed);
            }
            catch (OverflowException ex)
            {
                throw new InvalidDataException("Petit Planet block totals exceed Int64.", ex);
            }
        }

        var nodeCount = cursor.ReadInt32();
        if (nodeCount < 0 || nodeCount > cursor.Remaining / (8 + 8 + 4 + 1))
            throw new InvalidDataException($"Petit Planet node count {nodeCount} is invalid for its table.");
        var nodes = new BundleNode[ArrayCapacity.Length(nodeCount)];
        for (var i = 0; i < nodes.Length; i++)
        {
            if ((i & 1023) == 0) cancellationToken.ThrowIfCancellationRequested();
            var offset = cursor.ReadInt64();
            var size = cursor.ReadInt64();
            var flags = cursor.ReadUInt32();
            var path = cursor.ReadStringToNull();
            if (offset < 0 || size < 0 || offset > decodedTotal || size > decodedTotal - offset)
                throw new InvalidDataException($"Petit Planet node '{path}' range is outside the decoded blocks.");
            nodes[i] = new(offset, size, flags, path);
        }

        var dataOffset = Align16(checked(blocksInfoOffset + compressedInfoSize));
        if (dataOffset > declaredSize || compressedTotal > declaredSize - dataOffset)
            throw new InvalidDataException(
                "Petit Planet compressed blocks exceed the declared bundle size.");
        return new(declaredSize, dataOffset, blocks, nodes);
    }

    private static void ReadHeader(IRandomAccessSource source, out byte[] header, out long blocksInfoOffset)
    {
        Span<byte> prefix = stackalloc byte[PrefixBytes];
        source.ReadExactly(0, prefix);
        var key1 = BinaryPrimitives.ReadUInt32BigEndian(prefix[7..]);
        var key2 = BinaryPrimitives.ReadUInt64BigEndian(prefix[11..]);
        header = prefix[19..PrefixBytes].ToArray();
        PetitPlanetCipher.Decrypt(header, key1, key2, keysAreScrambled: true);
        blocksInfoOffset = Align16(PrefixBytes);
        if (blocksInfoOffset > source.Length)
            throw new InvalidDataException("Petit Planet bundle does not contain its blocks-info offset.");
    }

    private static long Align16(long value) => (value + 15) & ~15L;
}
