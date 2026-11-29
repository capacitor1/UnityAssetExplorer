// BH3 UnityFS header and block protocol: AnimeStudio/BundleFile.cs + Crypto/XORShift128.cs (MIT).
// The handler is registered only by the explicitly selected Honkai Impact 3rd plugin.
using UnityAssetExplorer.Core.Diagnostics;
using UnityAssetExplorer.Core.Formats.Container.Bundle;
using UnityAssetExplorer.Core.Games.Bh3.Crypto;
using UnityAssetExplorer.Core.IO;
using UnityAssetExplorer.Core.IO.Buffers;

namespace UnityAssetExplorer.Core.Games.Bh3.Containers;

internal readonly record struct Bh3BundleBlock(uint UncompressedSize, uint CompressedSize, ushort Flags)
{
    internal int Compression => Flags & (ushort)BundleBlockFlags.CompressionTypeMask;
}

internal sealed record Bh3BundleLayout(
    long Size, uint Flags, long BlocksInfoOffset, long DataOffset,
    Bh3BundleBlock[] Blocks, BundleNode[] Nodes);

/// <summary>Reads the encrypted header and blocks-info of one BH3 UnityFS unit.</summary>
internal static class Bh3BundleLayoutReader
{
    private static ReadOnlySpan<byte> Signature => "UnityFS\0"u8;

    private readonly record struct Header(
        long Size, uint Flags, uint UncompressedInfoSize, uint CompressedInfoSize,
        long HeaderEnd, long BlocksInfoOffset);

    internal static bool TryGetUnitLength(IRandomAccessSource source, out long length)
    {
        length = 0;
        if (!TryReadHeader(source, out var header)) return false;
        length = header.Size;
        return true;
    }

    internal static Bh3BundleLayout Read(IRandomAccessSource source, CancellationToken cancellationToken)
    {
        if (!TryReadHeader(source, out var header))
        {
            throw new InvalidDataException("Not a BH3 encrypted UnityFS bundle header.");
        }

        var info = DecodeBlocksInfo(source, header, cancellationToken);
        var (blocks, nodes) = ReadTables(info, cancellationToken);

        var blocksInfoAtEnd = (header.Flags & (uint)BundleArchiveFlags.BlocksInfoAtTheEnd) != 0;
        var dataOffset = blocksInfoAtEnd ? header.HeaderEnd : header.BlocksInfoOffset + header.CompressedInfoSize;
        if ((header.Flags & (uint)BundleArchiveFlags.BlockInfoNeedPaddingAtStart) != 0)
        {
            dataOffset = checked((dataOffset + 15) & ~15L);
        }

        long compressedTotal = 0;
        long uncompressedTotal = 0;
        foreach (var block in blocks)
        {
            compressedTotal = checked(compressedTotal + block.CompressedSize);
            uncompressedTotal = checked(uncompressedTotal + block.UncompressedSize);
        }

        var dataEnd = blocksInfoAtEnd ? header.BlocksInfoOffset : header.Size;
        SourceGuard.ValidateRange(dataOffset, compressedTotal, dataEnd);
        foreach (var node in nodes)
        {
            SourceGuard.ValidateRange(node.Offset, node.Size, uncompressedTotal);
        }

        return new(header.Size, header.Flags, header.BlocksInfoOffset, dataOffset, blocks, nodes);
    }

    /// <summary>
    /// Validates the encrypted header without decoding blocks. A key value of 11 or less is the
    /// AnimeStudio fallback for an unencrypted UnityFS header and is left to the standard handler.
    /// </summary>
    private static bool TryReadHeader(IRandomAccessSource source, out Header header)
    {
        header = default;
        if (source.Length < Signature.Length + 4 + 20) return false;

        try
        {
            var cursor = new SourceCursor(source, 0, source.Length, ByteOrder.BigEndian,
                bufferSize: (int)Math.Min(source.Length, 4096));
            var signature = cursor.ReadStringToNull();
            if (signature != "UnityFS") return false;

            var key = cursor.ReadUInt32();
            if (key <= 11) return false;

            var cipher = new Bh3HeaderCipher(key);
            var flags = cipher.DecryptUInt32(cursor.ReadUInt32());
            var size = cipher.DecryptInt64(cursor.ReadInt64());
            var uncompressedInfoSize = cipher.DecryptUInt32(cursor.ReadUInt32());
            var compressedInfoSize = cipher.DecryptUInt32(cursor.ReadUInt32());

            // The two header strings are random-looking and ignored by AnimeStudio for BH3. They
            // still have to be consumed because the blocks-info follows them.
            cursor.ReadStringToNull();
            cursor.ReadStringToNull();
            var headerEnd = cursor.Position;

            if (size <= 0 || size > source.Length) return false;
            if (uncompressedInfoSize == 0 || compressedInfoSize == 0) return false;
            if (compressedInfoSize > size) return false;
            var compression = flags & (uint)BundleArchiveFlags.CompressionTypeMask;
            if (compression > 5) return false;

            var blocksInfoAtEnd = (flags & (uint)BundleArchiveFlags.BlocksInfoAtTheEnd) != 0;
            var blocksInfoOffset = blocksInfoAtEnd ? size - compressedInfoSize : headerEnd;
            if (blocksInfoOffset < 0 || blocksInfoOffset > size) return false;
            if (compressedInfoSize > (ulong)(size - blocksInfoOffset)) return false;
            if (!blocksInfoAtEnd && headerEnd > size) return false;

            header = new(size, flags, uncompressedInfoSize, compressedInfoSize, headerEnd, blocksInfoOffset);
            return true;
        }
        catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException or ArgumentOutOfRangeException
            or OverflowException)
        {
            return false;
        }
    }

    private static byte[] DecodeBlocksInfo(IRandomAccessSource source, Header header,
        CancellationToken cancellationToken)
    {
        if (header.UncompressedInfoSize > Array.MaxLength || header.CompressedInfoSize > Array.MaxLength)
        {
            throw new SystemCapacityException(
                $"BH3 blocks-info is {header.CompressedInfoSize}/{header.UncompressedInfoSize} bytes; " +
                $"the CLR array limit is {Array.MaxLength}.");
        }

        var compressed = new byte[(int)header.CompressedInfoSize];
        source.ReadExactly(header.BlocksInfoOffset, compressed);
        var info = new byte[(int)header.UncompressedInfoSize];
        var compression = (int)(header.Flags & (uint)BundleArchiveFlags.CompressionTypeMask);
        int written;
        switch (compression)
        {
            case 0:
                if (compressed.Length != info.Length)
                    throw new InvalidDataException("BH3 uncompressed blocks-info size mismatch.");
                compressed.CopyTo(info, 0);
                written = info.Length;
                break;

            case 1:
                using (var output = new MemoryStream(info, writable: true))
                {
                    LzmaBlockDecoder.Decompress(compressed, compressed.Length, info.Length, output);
                }

                written = info.Length;
                break;

            case 2:
            case 3:
                written = Lz4BlockDecoder.Decompress(compressed, info);
                break;

            case 5:
                if (Bh3Mr0kCipher.HasMagic(compressed))
                {
                    var payloadOffset = new Bh3Mr0kCipher().DecryptInPlace(compressed);
                    written = Lz4BlockDecoder.Decompress(compressed.AsSpan(payloadOffset), info);
                }
                else
                {
                    // AnimeStudio falls through to Lz4HC when the flag is 5 but no 'mr0k' tag exists.
                    written = Lz4BlockDecoder.Decompress(compressed, info);
                }

                break;

            default:
                throw new NotSupportedException($"BH3 blocks-info compression {compression} is not supported.");
        }

        if (written != info.Length)
        {
            throw new InvalidDataException(
                $"BH3 blocks-info wrote {written} bytes, expected {info.Length}.");
        }

        cancellationToken.ThrowIfCancellationRequested();
        return info;
    }

    private static (Bh3BundleBlock[] Blocks, BundleNode[] Nodes) ReadTables(byte[] blocksInfo,
        CancellationToken cancellationToken)
    {
        using var source = new MemorySource(blocksInfo, blocksInfo.Length, "bh3-blocksinfo");
        var cursor = new SourceCursor(source, 0, source.Length, ByteOrder.BigEndian,
            bufferSize: (int)Math.Min(source.Length, 32 << 10), cancellationToken: cancellationToken);
        cursor.Skip(16); // uncompressed data hash

        var blockCount = cursor.ReadCount(10, trailingBytes: 4);
        var blocks = new Bh3BundleBlock[ArrayCapacity.Length(blockCount)];
        for (var i = 0; i < blocks.Length; i++)
        {
            var uncompressed = cursor.ReadUInt32();
            var compressed = cursor.ReadUInt32();
            var flags = cursor.ReadUInt16();
            blocks[i] = new(uncompressed, compressed, flags);
        }

        var nodeCount = cursor.ReadCount(21);
        var nodes = new BundleNode[ArrayCapacity.Length(nodeCount)];
        for (var i = 0; i < nodes.Length; i++)
        {
            var offset = cursor.ReadInt64();
            var size = cursor.ReadInt64();
            var flags = cursor.ReadUInt32();
            var path = cursor.ReadStringToNull();
            nodes[i] = new(offset, size, flags, path);
        }

        return (blocks, nodes);
    }
}
