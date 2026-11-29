// ENCR/UnityFS header and block protocol: AnimeStudio/BundleFile.cs + Crypto/Mr0kUtils.cs (MIT).
// The handler is registered only by the explicitly selected HSR plugin.
using System.Buffers.Binary;
using UnityAssetExplorer.Core.Formats.Container.Bundle;
using UnityAssetExplorer.Core.Games.Hsr.Crypto;
using UnityAssetExplorer.Core.IO;
using UnityAssetExplorer.Core.IO.Buffers;
using UnityAssetExplorer.Core.IO.Cache;

namespace UnityAssetExplorer.Core.Games.Hsr.Containers;

internal sealed record HsrBundleBlock(uint UncompressedSize, uint CompressedSize, ushort Flags)
{
    internal uint Compression => (uint)(Flags & 0x3F);
}

internal sealed record HsrBundleLayout(
    string Signature, long Size, uint CompressedBlocksInfoSize, uint UncompressedBlocksInfoSize,
    uint Flags, bool HasUncompressedDataHash, long BlocksInfoOffset, long DataOffset,
    HsrBundleBlock[] Blocks, BundleNode[] Nodes)
{
    internal bool BlocksInfoAtEnd => (Flags & (uint)BundleArchiveFlags.BlocksInfoAtTheEnd) != 0;
}

internal static class HsrBundleLayoutReader
{
    private static ReadOnlySpan<byte> EncrMagic => "ENCR\0"u8;

    internal static bool HasEncrSignature(IRandomAccessSource source)
    {
        if (source.Length < EncrMagic.Length) return false;
        Span<byte> header = stackalloc byte[EncrMagic.Length];
        source.ReadExactly(0, header);
        return header.SequenceEqual(EncrMagic);
    }

    internal static bool TryGetUnitLength(IRandomAccessSource source, out long length)
    {
        length = 0;
        if (source.Length < 13) return false;
        Span<byte> header = stackalloc byte[13];
        source.ReadExactly(0, header);
        if (!header[..EncrMagic.Length].SequenceEqual(EncrMagic)) return false;
        var declared = BinaryPrimitives.ReadInt64BigEndian(header[EncrMagic.Length..]);
        if (declared <= 0 || declared > source.Length) return false;
        length = declared;
        return true;
    }

    internal static HsrBundleLayout Read(IRandomAccessSource source, TempCache cache,
        CancellationToken cancellationToken)
    {
        var cursor = new SourceCursor(source, 0, source.Length, ByteOrder.BigEndian,
            bufferSize: (int)Math.Min(source.Length, 4096), cancellationToken: cancellationToken);
        var signature = cursor.ReadStringToNull();
        bool hasUncompressedDataHash;
        if (signature == "ENCR")
        {
            // ENCR is an HSR bundle: version 6 semantics with no uncompressed-data hash and
            // no 16-byte blocks-info alignment, even when the reference labels it version 7.
            hasUncompressedDataHash = false;
        }
        else if (signature == "UnityFS")
        {
            cursor.ReadUInt32();
            cursor.ReadStringToNull();
            cursor.ReadStringToNull();
            hasUncompressedDataHash = true;
        }
        else
        {
            throw new InvalidDataException($"Unsupported HSR bundle signature '{signature}'.");
        }

        var size = cursor.ReadInt64();
        var compressedBlocksInfoSize = cursor.ReadUInt32();
        var uncompressedBlocksInfoSize = cursor.ReadUInt32();
        var flags = cursor.ReadUInt32();
        if (size <= 0 || size > source.Length)
            throw new InvalidDataException($"HSR bundle declares {size} bytes; source is {source.Length}.");
        if (compressedBlocksInfoSize == 0 || uncompressedBlocksInfoSize == 0)
            throw new InvalidDataException("HSR bundle has an empty blocks-info table.");

        var blocksInfoAtEnd = (flags & (uint)BundleArchiveFlags.BlocksInfoAtTheEnd) != 0;
        var headerEnd = cursor.Position;
        var blocksInfoOffset = blocksInfoAtEnd ? size - compressedBlocksInfoSize : headerEnd;
        if (blocksInfoOffset < 0 || compressedBlocksInfoSize > (ulong)(size - blocksInfoOffset))
            throw new InvalidDataException("HSR blocks-info range is outside the bundle.");

        var dataOffset = blocksInfoAtEnd ? headerEnd : blocksInfoOffset + compressedBlocksInfoSize;
        if ((flags & (uint)BundleArchiveFlags.BlockInfoNeedPaddingAtStart) != 0)
            dataOffset = checked((dataOffset + 15) & ~15L);

        using var infoSource = DecodeBlocksInfo(source, cache, blocksInfoOffset, compressedBlocksInfoSize,
            uncompressedBlocksInfoSize, flags, cancellationToken);
        var (blocks, nodes) = ReadTables(infoSource, hasUncompressedDataHash, cancellationToken);

        long compressedTotal = 0;
        long uncompressedTotal = 0;
        foreach (var block in blocks)
        {
            compressedTotal = checked(compressedTotal + block.CompressedSize);
            uncompressedTotal = checked(uncompressedTotal + block.UncompressedSize);
        }
        var dataEnd = blocksInfoAtEnd ? blocksInfoOffset : size;
        SourceGuard.ValidateRange(dataOffset, compressedTotal, dataEnd);
        foreach (var node in nodes) SourceGuard.ValidateRange(node.Offset, node.Size, uncompressedTotal);

        return new(signature, size, compressedBlocksInfoSize, uncompressedBlocksInfoSize, flags,
            hasUncompressedDataHash, blocksInfoOffset, dataOffset, blocks, nodes);
    }

    private static IRandomAccessSource DecodeBlocksInfo(IRandomAccessSource source, TempCache cache,
        long offset, uint compressedSize, uint uncompressedSize, uint flags, CancellationToken cancellationToken)
    {
        var compression = flags & 0x3F;
        // `input` always owns one source at a time; `decrypted` owns the Mr0k array owner. The
        // finally block disposes both because `input` may be a non-owning slice of `decrypted`.
        IRandomAccessSource input = source.Slice(offset, compressedSize);
        MemorySource? decrypted = null;
        try
        {
            if (compression == 5) // Lz4Mr0k
            {
                input.Dispose();
                if (compressedSize > Array.MaxLength)
                    throw new InvalidDataException($"HSR Mr0k blocks-info is {compressedSize} bytes; the CLR array limit is {Array.MaxLength}.");
                var buffer = new byte[(int)compressedSize];
                source.ReadExactly(offset, buffer);
                if (!HsrMr0kCipher.HasMagic(buffer))
                    throw new InvalidDataException("HSR blocks-info declares Mr0k but has no 'mr0k' envelope.");
                var payload = new HsrMr0kCipher().DecryptInPlace(buffer);
                decrypted = new MemorySource(buffer, buffer.Length, source.Name + "[mr0k]");
                input = decrypted.Slice(payload, buffer.Length - payload, source.Name + "[mr0k-payload]");
                compression = 2;
            }

            var algorithm = compression switch
            {
                0 => BundleCompression.None,
                1 => BundleCompression.Lzma,
                2 => BundleCompression.Lz4,
                3 => BundleCompression.Lz4Hc,
                _ => throw new NotSupportedException($"HSR blocks-info compression {compression} is not supported."),
            };
            var output = new RoutedCacheStream(cache, "hsr-blocks-info",
                expectedLength: uncompressedSize, cancellationToken: cancellationToken);
            try
            {
                ManagedBundleBlockDecoder.Decode(algorithm, input, output, uncompressedSize, cancellationToken);
                if (output.Length != uncompressedSize)
                    throw new InvalidDataException("HSR blocks-info decoder did not write the declared length.");
                return output.Complete();
            }
            catch
            {
                output.Dispose();
                throw;
            }
        }
        finally
        {
            input.Dispose();
            decrypted?.Dispose();
        }
    }

    private static (HsrBundleBlock[] Blocks, BundleNode[] Nodes) ReadTables(
        IRandomAccessSource blocksInfo, bool hasUncompressedDataHash, CancellationToken cancellationToken)
    {
        var cursor = new SourceCursor(blocksInfo, 0, blocksInfo.Length, ByteOrder.BigEndian,
            bufferSize: (int)Math.Min(blocksInfo.Length, 32 << 10), cancellationToken: cancellationToken);
        if (hasUncompressedDataHash) cursor.Skip(16);

        var blockCount = cursor.ReadCount(10, trailingBytes: 4);
        var blocks = new HsrBundleBlock[ArrayCapacity.Length(blockCount)];
        for (var i = 0; i < blocks.Length; i++)
        {
            var uncompressedSize = cursor.ReadUInt32();
            var compressedSize = cursor.ReadUInt32();
            var blockFlags = cursor.ReadUInt16();
            blocks[i] = new(uncompressedSize, compressedSize, blockFlags);
        }

        // The block table is followed directly by the node count, matching AnimeStudio's
        // BundleFile.ReadBlocksInfoAndDirectory. There is no extra 4-byte block-count word here;
        // consuming one would shift the node table and silently produce zero nodes.
        var nodeCount = cursor.ReadCount(21);
        var nodes = new BundleNode[ArrayCapacity.Length(nodeCount)];
        for (var i = 0; i < nodes.Length; i++)
        {
            var offset = cursor.ReadInt64();
            var size = cursor.ReadInt64();
            var nodeFlags = cursor.ReadUInt32();
            var path = cursor.ReadStringToNull();
            nodes[i] = new(offset, size, nodeFlags, path);
        }
        return (blocks, nodes);
    }
}



