using UnityAssetExplorer.Core.Diagnostics;
using UnityAssetExplorer.Core.Formats.Container.Bundle;
using UnityAssetExplorer.Core.Games.Guilongchao.Crypto;
using UnityAssetExplorer.Core.IO;
using UnityAssetExplorer.Core.IO.Buffers;

namespace UnityAssetExplorer.Core.Games.Guilongchao.Containers;

/// <summary>
/// One GuiLongChao UnityFS unit. Every <c>.dab</c> file is a plain concatenation of these units,
/// so the handler consumes exactly <see cref="Size"/> bytes and lets the session continue with the
/// remainder.
/// </summary>
internal sealed record GuilongchaoBundleLayout
{
    public required uint Version { get; init; }
    public required uint Flags { get; init; }
    public required long Size { get; init; }
    public required long DataOffset { get; init; }
    public required long DataLength { get; init; }
    public required GuilongchaoBundleBlock[] Blocks { get; init; }
    public required BundleNode[] Nodes { get; init; }
    public required GuilongchaoBlockCipher? Cipher { get; init; }
}

internal readonly record struct GuilongchaoBundleBlock(uint UncompressedSize, uint CompressedSize, ushort Flags)
{
    public BundleCompression Compression => UnityFsHeader.ToCompression((uint)(Flags & 0x3F));
}

/// <summary>
/// Parses GuiLongChao's UnityFS header, the private 12-byte record, the (zero-history) blocks-info
/// table and the node table. Unit boundaries come from the header's own <c>size</c> field.
/// </summary>
internal static class GuilongchaoBundleLayoutReader
{
    private const string Signature = "UnityFS";

    public static bool TryGetUnitLength(IRandomAccessSource source, out long length)
    {
        length = 0;
        if (source.Length < 32)
        {
            return false;
        }

        try
        {
            var cursor = new SourceCursor(source, 0, source.Length, ByteOrder.BigEndian,
                bufferSize: (int)Math.Min(source.Length, 4096));
            if (cursor.ReadStringToNull() != Signature)
            {
                return false;
            }

            var version = cursor.ReadUInt32();
            if (version is < 6 or > 8)
            {
                return false;
            }

            cursor.ReadStringToNull(); // unityVersion
            cursor.ReadStringToNull(); // unityRevision
            var size = cursor.ReadInt64();
            if (size <= 0 || size > source.Length)
            {
                return false;
            }

            length = size;
            return true;
        }
        catch (InvalidDataException)
        {
            return false;
        }
    }

    public static GuilongchaoBundleLayout Read(IRandomAccessSource source, CancellationToken cancellationToken)
    {
        var cursor = new SourceCursor(source, 0, source.Length, ByteOrder.BigEndian,
            bufferSize: (int)Math.Min(source.Length, 4096), cancellationToken: cancellationToken);

        var signature = cursor.ReadStringToNull();
        if (signature != Signature)
        {
            throw new InvalidDataException($"Unsupported bundle signature '{signature}'.");
        }

        var version = cursor.ReadUInt32();
        if (version is < 6 or > 8)
        {
            throw new NotSupportedException($"UnityFS version {version} is not supported.");
        }

        cursor.ReadStringToNull(); // unityVersion
        cursor.ReadStringToNull(); // unityRevision
        var size = cursor.ReadInt64();
        var compressedBlocksInfoSize = cursor.ReadUInt32();
        var uncompressedBlocksInfoSize = cursor.ReadUInt32();
        var flags = cursor.ReadUInt32();

        if (size <= 0)
        {
            throw new InvalidDataException($"Bundle header size {size} is invalid.");
        }

        if (size > source.Length)
        {
            throw new InvalidDataException(
                $"Bundle header size {size} exceeds source length {source.Length}; the input is truncated.");
        }

        if (compressedBlocksInfoSize == 0 || uncompressedBlocksInfoSize == 0)
        {
            throw new InvalidDataException("Bundle has empty blocks-info.");
        }

        // The private record replaces UnityCN's 0x46-byte signature/info pair. It is present when the
        // archive advertises UnityCN encryption; its payload derives the control-byte rotation table.
        GuilongchaoBlockCipher? cipher = null;
        if ((flags & (uint)(BundleArchiveFlags.UnityCnEncryption |
            BundleArchiveFlags.UnityCnEncryption2)) != 0)
        {
            if (source.Length - cursor.Position < GuilongchaoBlockCipher.RecordSize)
            {
                throw new InvalidDataException("GuiLongChao header record is outside the bundle.");
            }

            Span<byte> record = stackalloc byte[GuilongchaoBlockCipher.RecordSize];
            cursor.ReadExactly(record);
            cipher = GuilongchaoBlockCipher.FromRecord(record[4..]);
            cursor.Align(4);
        }

        if (version >= 7)
        {
            cursor.Align(16);
        }

        var blocksInfoOffset = (flags & (uint)BundleArchiveFlags.BlocksInfoAtTheEnd) != 0
            ? size - compressedBlocksInfoSize
            : cursor.Position;
        var headerEnd = cursor.Position;

        if (blocksInfoOffset < 0 || blocksInfoOffset + compressedBlocksInfoSize > source.Length)
        {
            throw new InvalidDataException("Blocks-info range is outside the bundle.");
        }

        var compressedInfo = new byte[ArrayCapacity.Length(compressedBlocksInfoSize)];
        using (var infoSource = source.Slice(blocksInfoOffset, compressedBlocksInfoSize))
        {
            infoSource.ReadExactly(0, compressedInfo);
        }

        var uncompressedInfo = new byte[ArrayCapacity.Length(uncompressedBlocksInfoSize)];
        var infoCompression = UnityFsHeader.ToCompression(flags & (uint)BundleArchiveFlags.CompressionTypeMask);
        switch (infoCompression)
        {
            case BundleCompression.None:
                if (compressedInfo.Length != uncompressedInfo.Length)
                {
                    throw new InvalidDataException("Blocks-info size mismatch.");
                }

                compressedInfo.CopyTo(uncompressedInfo, 0);
                break;

            case BundleCompression.Lz4:
            case BundleCompression.Lz4Hc:
                // Blocks-info is the first block of the unit's LZ4 stream: distances before its
                // start address the compressor's zero-filled 64 KiB window.
                GuilongchaoZeroHistoryLz4.Decompress(compressedInfo, uncompressedInfo);
                break;

            default:
                throw new NotSupportedException(
                    $"Blocks-info compression {infoCompression} is not supported for GuiLongChao bundles.");
        }

        var (blocks, nodes) = ReadTables(uncompressedInfo);

        var dataOffset = (flags & (uint)BundleArchiveFlags.BlocksInfoAtTheEnd) != 0
            ? headerEnd
            : blocksInfoOffset + compressedBlocksInfoSize;
        if ((flags & (uint)BundleArchiveFlags.BlockInfoNeedPaddingAtStart) != 0)
        {
            dataOffset = (dataOffset + 15) & ~15L;
        }

        long compressedTotal = 0;
        long uncompressedTotal = 0;
        foreach (var block in blocks)
        {
            compressedTotal = checked(compressedTotal + block.CompressedSize);
            uncompressedTotal = checked(uncompressedTotal + block.UncompressedSize);
        }

        var dataEnd = (flags & (uint)BundleArchiveFlags.BlocksInfoAtTheEnd) != 0 ? blocksInfoOffset : size;
        SourceGuard.ValidateRange(dataOffset, compressedTotal, dataEnd);
        foreach (var node in nodes)
        {
            SourceGuard.ValidateRange(node.Offset, node.Size, uncompressedTotal);
        }

        return new GuilongchaoBundleLayout
        {
            Version = version,
            Flags = flags,
            Size = size,
            DataOffset = dataOffset,
            DataLength = uncompressedTotal,
            Blocks = blocks,
            Nodes = nodes,
            Cipher = cipher,
        };
    }

    private static (GuilongchaoBundleBlock[] Blocks, BundleNode[] Nodes) ReadTables(byte[] blocksInfo)
    {
        using var source = new MemorySource(blocksInfo, blocksInfo.Length, "guilongchao-blocksinfo");
        var cursor = new SourceCursor(source, 0, source.Length, ByteOrder.BigEndian);
        cursor.Skip(16); // uncompressed data hash

        var blockCount = cursor.ReadCount(10, trailingBytes: 4);
        var blocks = new GuilongchaoBundleBlock[ArrayCapacity.Length(blockCount)];
        for (var i = 0; i < blockCount; i++)
        {
            var uncompressed = cursor.ReadUInt32();
            var compressed = cursor.ReadUInt32();
            var blockFlags = cursor.ReadUInt16();
            blocks[i] = new GuilongchaoBundleBlock(uncompressed, compressed, blockFlags);
        }

        var nodeCount = cursor.ReadCount(21);
        var nodes = new BundleNode[ArrayCapacity.Length(nodeCount)];
        for (var i = 0; i < nodeCount; i++)
        {
            var offset = cursor.ReadInt64();
            var nodeSize = cursor.ReadInt64();
            var nodeFlags = cursor.ReadUInt32();
            var path = cursor.ReadStringToNull();
            nodes[i] = new BundleNode(offset, nodeSize, nodeFlags, path);
        }

        return (blocks, nodes);
    }
}
