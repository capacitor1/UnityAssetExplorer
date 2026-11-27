using UnityAssetExplorer.Core.Diagnostics;
using UnityAssetExplorer.Core.Formats.Container;
using UnityAssetExplorer.Core.Formats.Container.Bundle;
using UnityAssetExplorer.Core.IO;
using UnityAssetExplorer.Core.IO.Buffers;
using UnityAssetExplorer.Core.IO.Cache;

namespace UnityAssetExplorer.Core.Games.AzurePromilia.Containers;

/// <summary>
/// Azure Promilia UnityFS bundles. Follows AnimeStudio's BundleFile flow exactly: read the header,
/// consume the UnityCN record when the archive flag is set, align to 16, read the (plain) blocks-info,
/// then decrypt every block whose block flag has the UnityCN bit before its normal decompression.
/// </summary>
/// <remarks>
/// The game key and accepted signature belong to the plugin; the cipher itself lives in
/// <see cref="UnityCnCipher"/> because the scheme is not exclusive to one title.
/// </remarks>
public sealed class AzurePromiliaBundleHandler : IContainerHandler
{
    private const string Signature = "UnityFS";
    private const string StandardUnityCnSignature = "#$unity3dchina!@";
    private const string ManjuuUnityCnSignature = "#$manjuuunity*!@";

    /// <summary>Fixed UnityCN key used by both CBT2 and release builds.</summary>
    private static readonly byte[] GameKey = Convert.FromHexString("7a346c32336268352333356826333231");

    private static readonly string[] Signatures = [StandardUnityCnSignature, ManjuuUnityCnSignature];

    public string Name => "enc.azurepromilia.unityfs";

    public bool CanOpen(IRandomAccessSource source)
    {
        if (source.Length < Signature.Length + 1) return false;
        Span<byte> head = stackalloc byte[Signature.Length + 1];
        source.ReadExactly(0, head);
        return head.SequenceEqual("UnityFS\0"u8);
    }

    public IAssetContainer Open(IRandomAccessSource source, ContainerReadContext context,
        CancellationToken cancellationToken = default)
    {
        var layout = ReadLayout(source, context.Diagnostics, cancellationToken);
        context.Trace(new(Name + ".header", source.Name, layout.Size, layout.DataLength,
            Detail: $"version={layout.Version}, flags=0x{layout.Flags:X}, blocks={layout.Blocks.Length}, " +
                $"nodes={layout.Nodes.Length}, unityCn={layout.UnityCn is not null}"));

        using var output = new RoutedCacheStream(context.Cache, "azurepromilia-bundle",
            expectedLength: layout.DataLength, cancellationToken: cancellationToken);
        var position = layout.DataOffset;
        for (var i = 0; i < layout.Blocks.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var block = layout.Blocks[i];
            using var input = source.Slice(position, block.CompressedSize, source.Name + "[block]");
            position = checked(position + block.CompressedSize);
            WriteBlock(block, i, input, output, layout.UnityCn, cancellationToken);
        }

        if (output.Length != layout.DataLength)
        {
            throw new InvalidDataException(
                $"Bundle decoded {output.Length} bytes, expected {layout.DataLength}.");
        }

        var decoded = output.Complete();
        context.Trace(new(Name + ".blocks", source.Name, layout.Size, layout.DataLength,
            Detail: "UnityCN + LZ4/LZMA blocks -> session RAM/VFS cache"));
        return new AzurePromiliaContainer(layout, decoded);
    }

    private static void WriteBlock(AzurePromiliaBlock block, int index, IRandomAccessSource input,
        Stream output, UnityCnCipher? cipher, CancellationToken cancellationToken)
    {
        var compression = UnityFsHeader.ToCompression((uint)(block.Flags & 0x3F));

        // AnimeStudio applies UnityCN only to LZ4 blocks. An uncompressed block keeps its payload
        // verbatim even when the 0x100 state bit is set, so decryption must not run for it.
        if (compression == BundleCompression.None)
        {
            if (block.CompressedSize != block.UncompressedSize)
            {
                throw new InvalidDataException("Uncompressed block size mismatch.");
            }

            input.CopyTo(output, cancellationToken);
            return;
        }

        var encrypted = (block.Flags & UnityCnCipher.BlockEncryptedBit) != 0;

        // Decryption and decompression need the block resident; the read is bounded by the block's
        // own declared compressed size, not by a policy cap.
        if (block.CompressedSize > Array.MaxLength || block.UncompressedSize > Array.MaxLength)
        {
            throw new SystemCapacityException(
                $"Bundle block {index} is {block.CompressedSize}/{block.UncompressedSize} bytes; " +
                $"the CLR array limit is {Array.MaxLength}.");
        }

        var buffer = new byte[(int)block.CompressedSize];
        input.ReadExactly(0, buffer);
        if (encrypted)
        {
            if (cipher is null)
            {
                throw new InvalidDataException(
                    "Bundle block is UnityCN-encrypted but the archive carried no UnityCN record.");
            }

            cipher.DecryptBlock(buffer, index);
        }

        var decoded = new byte[(int)block.UncompressedSize];
        var written = compression switch
        {
            BundleCompression.Lz4 or BundleCompression.Lz4Hc => Lz4BlockDecoder.Decompress(buffer, decoded),
            _ => throw new NotSupportedException(
                $"Block compression {compression} is not supported for Azure Promilia bundles."),
        };
        if (written != decoded.Length)
        {
            throw new InvalidDataException(
                $"Block wrote {written} bytes, expected {decoded.Length}.");
        }

        output.Write(decoded);
    }

    private static AzurePromiliaBundleLayout ReadLayout(IRandomAccessSource source, DiagnosticBag diagnostics,
        CancellationToken cancellationToken)
    {
        var cursor = new SourceCursor(source, 0, source.Length, ByteOrder.BigEndian,
            bufferSize: (int)Math.Min(source.Length, 4096), cancellationToken: cancellationToken);

        var signature = cursor.ReadStringToNull();
        if (signature != Signature)
        {
            throw new InvalidDataException($"Unsupported bundle signature '{signature}'.");
        }

        var version = cursor.ReadUInt32();
        var unityVersion = cursor.ReadStringToNull();
        var unityRevision = cursor.ReadStringToNull();
        var size = cursor.ReadInt64();
        var compressedBlocksInfoSize = cursor.ReadUInt32();
        var uncompressedBlocksInfoSize = cursor.ReadUInt32();
        var flags = cursor.ReadUInt32();

        if (size <= 0)
            throw new InvalidDataException($"Bundle header size {size} is invalid.");
        if (size > source.Length)
            throw new InvalidDataException(
                $"Bundle header size {size} exceeds source length {source.Length}; the input is truncated.");

        if (compressedBlocksInfoSize == 0 || uncompressedBlocksInfoSize == 0)
        {
            throw new InvalidDataException("Bundle has empty blocks-info.");
        }

        // UnityCN record sits right after the header; its presence is signalled by the archive flag.
        UnityCnCipher? unityCn = null;
        if ((flags & (uint)BundleArchiveFlags.UnityCnEncryption) != 0 ||
            (flags & (uint)BundleArchiveFlags.UnityCnEncryption2) != 0)
        {
            // The record is 0x46 bytes; read a bounded slice and let the cipher advance the cursor.
            const int recordBytes = 0x46;
            if (cursor.Position + recordBytes > source.Length)
            {
                throw new InvalidDataException("UnityCN record is outside the bundle.");
            }

            var record = new byte[recordBytes + 1];
            using (var recordSource = source.Slice(cursor.Position, Math.Min(recordBytes + 1, source.Length - cursor.Position)))
            {
                recordSource.ReadExactly(0, record.AsSpan(0, (int)recordSource.Length));
            }

            var position = 0;
            unityCn = UnityCnCipher.Read(record, ref position, GameKey, Signatures);
            cursor.Position += position;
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

        var infoCompression = UnityFsHeader.ToCompression(flags & (uint)BundleArchiveFlags.CompressionTypeMask);
        var infoBytes = new byte[compressedBlocksInfoSize];
        using (var infoSource = source.Slice(blocksInfoOffset, compressedBlocksInfoSize))
        {
            infoSource.ReadExactly(0, infoBytes);
        }

        var uncompressedInfo = new byte[uncompressedBlocksInfoSize];
        switch (infoCompression)
        {
            case BundleCompression.None:
                if (infoBytes.Length != uncompressedInfo.Length)
                {
                    throw new InvalidDataException("Blocks-info size mismatch.");
                }

                infoBytes.CopyTo(uncompressedInfo, 0);
                break;
            case BundleCompression.Lz4:
            case BundleCompression.Lz4Hc:
                var infoWritten = Lz4BlockDecoder.Decompress(infoBytes, uncompressedInfo);
                if (infoWritten != uncompressedInfo.Length)
                {
                    throw new InvalidDataException(
                        $"Blocks-info wrote {infoWritten} bytes, expected {uncompressedInfo.Length}.");
                }

                break;
            default:
                throw new NotSupportedException(
                    $"Blocks-info compression {infoCompression} is not supported for Azure Promilia bundles.");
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

        return new AzurePromiliaBundleLayout
        {
            Version = version,
            Flags = flags,
            Size = size,
            DataOffset = dataOffset,
            DataLength = uncompressedTotal,
            Blocks = blocks,
            Nodes = nodes,
            UnityCn = unityCn,
        };
    }

    private static (AzurePromiliaBlock[] Blocks, BundleNode[] Nodes) ReadTables(byte[] blocksInfo)
    {
        using var source = new MemorySource(blocksInfo, blocksInfo.Length, "azurepromilia-blocksinfo");
        var cursor = new SourceCursor(source, 0, source.Length, ByteOrder.BigEndian);
        cursor.Skip(16); // uncompressed data hash

        var blockCount = cursor.ReadCount(10, trailingBytes: 4);
        var blocks = new AzurePromiliaBlock[ArrayCapacity.Length(blockCount)];
        for (var i = 0; i < blockCount; i++)
        {
            var uncompressed = cursor.ReadUInt32();
            var compressed = cursor.ReadUInt32();
            var flags = cursor.ReadUInt16();
            blocks[i] = new AzurePromiliaBlock(uncompressed, compressed, flags);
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

    private sealed class AzurePromiliaContainer(AzurePromiliaBundleLayout layout, IRandomAccessSource source)
        : IAssetContainer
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

internal readonly record struct AzurePromiliaBlock(uint UncompressedSize, uint CompressedSize, ushort Flags);

internal sealed record AzurePromiliaBundleLayout
{
    public required uint Version { get; init; }
    public required uint Flags { get; init; }
    public required long Size { get; init; }
    public required long DataOffset { get; init; }
    public required long DataLength { get; init; }
    public required AzurePromiliaBlock[] Blocks { get; init; }
    public required BundleNode[] Nodes { get; init; }
    public required UnityCnCipher? UnityCn { get; init; }
}



