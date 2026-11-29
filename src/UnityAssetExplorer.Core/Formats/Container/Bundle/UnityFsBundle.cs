using UnityAssetExplorer.Core.Diagnostics;
using UnityAssetExplorer.Core.IO;
using UnityAssetExplorer.Core.IO.Buffers;
using UnityAssetExplorer.Core.IO.Cache;

namespace UnityAssetExplorer.Core.Formats.Container.Bundle;

public enum BundleCompression
{
    None = 0,
    Lzma = 1,
    Lz4 = 2,
    Lz4Hc = 3,
    Lzham = 4,

    /// <summary>Standard zstd frame. Value 5 collides with private LZ4 variants; a plugin must decide.</summary>
    Zstd = 5,
    /// <summary>Algorithm identity only; private on-disk flags must be mapped by a selected capability.</summary>
    Oodle = 256,
    Unknown = 255,
}

[Flags]
public enum BundleArchiveFlags : uint
{
    CompressionTypeMask = 0x3F,
    BlocksAndDirectoryInfoCombined = 0x40,
    BlocksInfoAtTheEnd = 0x80,
    OldWebPluginCompatibility = 0x100,
    BlockInfoNeedPaddingAtStart = 0x200,
    UnityCnEncryption = 0x400,
    UnityCnEncryption2 = 0x1000,
}

[Flags]
public enum BundleBlockFlags : ushort
{
    CompressionTypeMask = 0x3F,
    Streamed = 0x40,
}

public sealed record UnityFsHeader(
    string Signature,
    uint Version,
    string UnityVersion,
    string UnityRevision,
    long Size,
    uint CompressedBlocksInfoSize,
    uint UncompressedBlocksInfoSize,
    BundleArchiveFlags Flags)
{
    public BundleCompression BlocksInfoCompression => ToCompression((uint)Flags & (uint)BundleArchiveFlags.CompressionTypeMask);

    internal static BundleCompression ToCompression(uint value) => value switch
    {
        0 => BundleCompression.None,
        1 => BundleCompression.Lzma,
        2 => BundleCompression.Lz4,
        3 => BundleCompression.Lz4Hc,
        4 => BundleCompression.Lzham,
        5 => BundleCompression.Zstd,
        _ => BundleCompression.Unknown,
    };
}

public sealed record BundleBlock(uint UncompressedSize, uint CompressedSize, BundleBlockFlags Flags)
{
    public BundleCompression Compression => UnityFsHeader.ToCompression((uint)Flags & (uint)BundleBlockFlags.CompressionTypeMask);
}

public sealed record BundleNode(long Offset, long Size, uint Flags, string Path);

/// <summary>
/// A materialized UnityFS bundle. Node views point into <see cref="Source"/>; the bundle owns it.
/// </summary>
public sealed class UnityFsBundle : IAssetContainer
{
    private readonly IRandomAccessSource _source;
    private bool _disposed;

    private UnityFsBundle(
        UnityFsHeader header,
        IReadOnlyList<BundleBlock> blocks,
        IReadOnlyList<BundleNode> nodes,
        IRandomAccessSource source)
    {
        Header = header;
        Blocks = blocks;
        Nodes = nodes;
        _source = source;
    }

    public UnityFsHeader Header { get; }
    public long InputLength => Header.Size;

    public IReadOnlyList<BundleBlock> Blocks { get; }

    public IReadOnlyList<BundleNode> Nodes { get; }

    public IRandomAccessSource Source => _source;

    public IRandomAccessSource OpenNode(int index)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var node = Nodes[index];
        return _source.Slice(node.Offset, node.Size, node.Path);
    }

    public static UnityFsBundle Open(
        IRandomAccessSource input,
        TempCache cache,
        DiagnosticBag diagnostics,
        UnityCnKey? unityCn = null,
        IBundlePrivateBlockCodec? privateBlocks = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(cache);
        ArgumentNullException.ThrowIfNull(diagnostics);

        cancellationToken.ThrowIfCancellationRequested();
        var cursor = new SourceCursor(input, 0, input.Length, ByteOrder.BigEndian,
            bufferSize: (int)Math.Min(input.Length, 4096), cancellationToken: cancellationToken);

        var signature = cursor.ReadStringToNull();
        if (signature != "UnityFS")
        {
            throw new InvalidDataException($"Unsupported bundle signature '{signature}'.");
        }

        var version = cursor.ReadUInt32();
        if (version is < 6 or > 8)
            throw new NotSupportedException($"UnityFS version {version} is not supported.");
        var unityVersion = cursor.ReadStringToNull();
        var unityRevision = cursor.ReadStringToNull();
        var size = cursor.ReadInt64();
        var compressedBlocksInfoSize = cursor.ReadUInt32();
        var uncompressedBlocksInfoSize = cursor.ReadUInt32();
        var flags = (BundleArchiveFlags)cursor.ReadUInt32();

        // The UnityCN record sits between the header and the version-7 alignment. Its presence and
        // flag variant are derived from the archive flags plus the Unity revision (older builds
        // reuse the padding bit); the key and accepted signatures come from the game plugin.
        UnityCnCipher? cipher = null;
        var legacyUnityCn = false;
        if (unityCn is not null)
        {
            var state = UnityCnCipher.ResolveArchiveState(unityRevision, flags);
            legacyUnityCn = state.LegacyEncryptionFlag;
            if (state.HasRecord)
            {
                cipher = ReadUnityCnRecord(input, cursor, unityCn);
            }
            else if (state.TryRecord && TryReadUnityCnRecord(input, cursor, unityCn, out var tentative))
            {
                cipher = tentative;
                // A recognized 0x200 record is an old UnityCN archive; that bit is encryption,
                // not blocks-info padding.
                legacyUnityCn = true;
            }
        }

        if (version >= 7)
        {
            cursor.Align(16);
        }

        if (size <= 0)
            throw new InvalidDataException($"Bundle header size {size} is invalid.");
        if (size > input.Length)
            throw new InvalidDataException(
                $"Bundle header size {size} exceeds source length {input.Length}; the input is truncated.");

        if (compressedBlocksInfoSize == 0 || uncompressedBlocksInfoSize == 0)
        {
            throw new InvalidDataException("Bundle has empty blocks-info.");
        }

        var blocksInfoOffset = (flags & BundleArchiveFlags.BlocksInfoAtTheEnd) != 0
            ? size - compressedBlocksInfoSize
            : cursor.Position;
        var headerEnd = cursor.Position;

        if (blocksInfoOffset < 0 || blocksInfoOffset + compressedBlocksInfoSize > input.Length)
        {
            throw new InvalidDataException("Blocks-info range is outside the bundle.");
        }

        var infoCompression = UnityFsHeader.ToCompression((uint)flags & (uint)BundleArchiveFlags.CompressionTypeMask);
        // Blocks-info keeps the archive compression code; private block codecs own data blocks only.
        var infoSource = Materialize(input.Slice(blocksInfoOffset, compressedBlocksInfoSize),
            [new BundleBlock(uncompressedBlocksInfoSize, compressedBlocksInfoSize,
                (BundleBlockFlags)infoCompression)], cache, null, null, cancellationToken);
        BundleBlock[] blocks;
        BundleNode[] nodes;
        try
        {
            (blocks, nodes) = ReadTables(infoSource, cancellationToken);
        }
        finally
        {
            infoSource.Dispose();
        }

        var dataOffset = (flags & BundleArchiveFlags.BlocksInfoAtTheEnd) != 0
            ? headerEnd
            : blocksInfoOffset + compressedBlocksInfoSize;
        if (!legacyUnityCn && (flags & BundleArchiveFlags.BlockInfoNeedPaddingAtStart) != 0)
        {
            dataOffset = checked((dataOffset + 15) & ~15L);
        }

        var compressedTotal = 0L;
        var uncompressedTotal = 0L;
        foreach (var block in blocks)
        {
            compressedTotal = checked(compressedTotal + block.CompressedSize);
            uncompressedTotal = checked(uncompressedTotal + block.UncompressedSize);
        }
        var dataEnd = (flags & BundleArchiveFlags.BlocksInfoAtTheEnd) != 0 ? blocksInfoOffset : size;
        SourceGuard.ValidateRange(dataOffset, compressedTotal, dataEnd);
        foreach (var node in nodes) SourceGuard.ValidateRange(node.Offset, node.Size, uncompressedTotal);

        var source = Materialize(input.Slice(dataOffset, compressedTotal), blocks, cache, cipher,
            privateBlocks, cancellationToken);
        try
        {
            return new UnityFsBundle(
                new UnityFsHeader(signature, version, unityVersion, unityRevision, size, compressedBlocksInfoSize, uncompressedBlocksInfoSize, flags),
                blocks, nodes, source);
        }
        catch
        {
            source.Dispose();
            throw;
        }
    }

    private static (BundleBlock[] Blocks, BundleNode[] Nodes) ReadTables(
        IRandomAccessSource blocksInfo, CancellationToken cancellationToken)
    {
        var infoCursor = new SourceCursor(blocksInfo, 0, blocksInfo.Length, ByteOrder.BigEndian,
            bufferSize: (int)Math.Min(blocksInfo.Length, 32 << 10), cancellationToken: cancellationToken);
        infoCursor.Skip(16); // uncompressed data hash

        var blockCount = infoCursor.ReadCount(10, trailingBytes: 4);

        var blocks = new BundleBlock[ArrayCapacity.Length(blockCount)];
        for (var i = 0; i < blockCount; i++)
        {
            var uncompressedSize = infoCursor.ReadUInt32();
            var compressedSize = infoCursor.ReadUInt32();
            var blockFlags = (BundleBlockFlags)infoCursor.ReadUInt16();
            blocks[i] = new BundleBlock(uncompressedSize, compressedSize, blockFlags);
        }

        var nodeCount = infoCursor.ReadCount(21);

        var nodes = new BundleNode[ArrayCapacity.Length(nodeCount)];
        for (var i = 0; i < nodeCount; i++)
        {
            var offset = infoCursor.ReadInt64();
            var nodeSize = infoCursor.ReadInt64();
            var nodeFlags = infoCursor.ReadUInt32();
            var path = infoCursor.ReadStringToNull();
            nodes[i] = new BundleNode(offset, nodeSize, nodeFlags, path);
        }

        return (blocks, nodes);
    }

    private static UnityCnCipher ReadUnityCnRecord(IRandomAccessSource input, SourceCursor cursor, UnityCnKey unityCn)
    {
        // u32 + info(16)+infoKey(16) + 1 + signature(16)+signatureKey(16) + 1
        const int recordBytes = 0x46;
        if (cursor.Position < 0 || input.Length - cursor.Position < recordBytes)
        {
            throw new InvalidDataException("UnityCN record is outside the bundle.");
        }

        var record = new byte[recordBytes];
        using (var slice = input.Slice(cursor.Position, recordBytes))
        {
            slice.ReadExactly(0, record);
        }

        var position = 0;
        var cipher = UnityCnCipher.Read(record, ref position, unityCn.Key.Span, unityCn.Signatures);
        cursor.Position += position;
        return cipher;
    }

    private static bool TryReadUnityCnRecord(IRandomAccessSource input, SourceCursor cursor, UnityCnKey unityCn,
        out UnityCnCipher? cipher)
    {
        // u32 + info(16)+infoKey(16) + 1 + signature(16)+signatureKey(16) + 1
        const int recordBytes = 0x46;
        if (cursor.Position < 0 || input.Length - cursor.Position < recordBytes)
        {
            cipher = null;
            return false;
        }

        var record = new byte[recordBytes];
        using (var slice = input.Slice(cursor.Position, recordBytes))
        {
            slice.ReadExactly(0, record);
        }

        var position = 0;
        if (!UnityCnCipher.TryRead(record, ref position, unityCn.Key.Span, unityCn.Signatures, out cipher))
        {
            return false;
        }

        cursor.Position += position;
        return true;
    }

    private static IRandomAccessSource Materialize(
        IRandomAccessSource input,
        BundleBlock[] blocks,
        TempCache cache,
        UnityCnCipher? cipher,
        IBundlePrivateBlockCodec? privateBlocks,
        CancellationToken cancellationToken)
    {
        long total = 0;
        foreach (var block in blocks)
        {
            total = checked(total + block.UncompressedSize);
        }

        var cacheKey = cache.CreateKey("bundle");
        try
        {
            using (var output = cache.CreateWriteStream(cacheKey, expectedLength: total, cancellationToken: cancellationToken))
            {
                WriteBlocks(input, blocks, output, cipher, privateBlocks, cancellationToken);
                output.Flush();
            }

            return cache.OpenSource(cacheKey);
        }
        catch
        {
            cache.Remove(cacheKey);
            throw;
        }
    }

    private static void WriteBlocks(
        IRandomAccessSource input,
        BundleBlock[] blocks,
        Stream output,
        UnityCnCipher? cipher,
        IBundlePrivateBlockCodec? privateBlocks,
        CancellationToken cancellationToken)
    {
        // Buffered decode is the fast path for blocks that fit a CLR array. Larger blocks stream
        // instead of being rejected; this is a memory/CPU strategy, not a resource limit.
        // The buffer is sized from the blocks that actually use it, so one oversized block does
        // not inflate the allocation for every other block.
        var maxLz4 = 0L;
        var maxCompressed = 0L;
        foreach (var block in blocks)
        {
            if (block.CompressedSize > Array.MaxLength) continue;
            var code = (uint)block.Flags & (uint)BundleBlockFlags.CompressionTypeMask;
            if (privateBlocks is not null && privateBlocks.Owns(code)) continue;
            switch (block.Compression)
            {
                case BundleCompression.Lz4:
                case BundleCompression.Lz4Hc:
                    if (block.UncompressedSize <= Array.MaxLength)
                    {
                        maxLz4 = Math.Max(maxLz4, block.UncompressedSize);
                    }

                    if (cipher is not null &&
                        (block.Flags & (BundleBlockFlags)UnityCnCipher.BlockEncryptedBit) != 0)
                    {
                        maxCompressed = Math.Max(maxCompressed, block.CompressedSize);
                    }

                    break;

                case BundleCompression.Lzma:
                case BundleCompression.Zstd:
                    maxCompressed = Math.Max(maxCompressed, block.CompressedSize);
                    break;
            }
        }

        var lz4Buffer = maxLz4 > 0 ? new byte[maxLz4] : null;
        var compressedBuffer = maxCompressed > 0 ? new byte[maxCompressed] : null;
        long position = 0;

        for (var index = 0; index < blocks.Length; index++)
        {
            var block = blocks[index];
            cancellationToken.ThrowIfCancellationRequested();
            using var compressed = input.Slice(position, block.CompressedSize);
            position = checked(position + block.CompressedSize);
            if (block.Compression == BundleCompression.None)
            {
                if (block.CompressedSize != block.UncompressedSize)
                {
                    throw new InvalidDataException("Uncompressed block size mismatch.");
                }

                compressed.CopyTo(output, cancellationToken);
                continue;
            }

            var compressionCode = (uint)block.Flags & (uint)BundleBlockFlags.CompressionTypeMask;
            if (privateBlocks is not null && privateBlocks.Owns(compressionCode))
            {
                // Codes 4/5 collide with LZHAM/Zstd, so the selected plugin decides their meaning.
                privateBlocks.Decode(compressionCode, compressed, output, block.UncompressedSize,
                    cancellationToken);
                continue;
            }

            switch (block.Compression)
            {
                case BundleCompression.Lz4:
                case BundleCompression.Lz4Hc:
                    if (cipher is not null &&
                        (block.Flags & (BundleBlockFlags)UnityCnCipher.BlockEncryptedBit) != 0)
                    {
                        if (compressedBuffer is not null && lz4Buffer is not null &&
                            block.CompressedSize <= compressedBuffer.Length &&
                            block.UncompressedSize <= lz4Buffer.Length)
                        {
                            var inputSpan = compressedBuffer.AsSpan(0, (int)block.CompressedSize);
                            compressed.ReadExactly(0, inputSpan);
                            cipher.DecryptBlock(inputSpan, index);
                            var outputSpan = lz4Buffer.AsSpan(0, (int)block.UncompressedSize);
                            var written = Lz4BlockDecoder.Decompress(inputSpan, outputSpan);
                            if (written != block.UncompressedSize)
                            {
                                throw new InvalidDataException(
                                    $"LZ4 block wrote {written} bytes, expected {block.UncompressedSize}.");
                            }

                            output.Write(outputSpan);
                        }
                        else
                        {
                            WriteDecryptedLz4Block(compressed, block, index, cipher, output);
                        }
                    }
                    else if (compressedBuffer is not null && lz4Buffer is not null &&
                        block.CompressedSize <= compressedBuffer.Length &&
                        block.UncompressedSize <= lz4Buffer.Length)
                    {
                        var inputSpan = compressedBuffer.AsSpan(0, (int)block.CompressedSize);
                        compressed.ReadExactly(0, inputSpan);
                        var outputSpan = lz4Buffer.AsSpan(0, (int)block.UncompressedSize);
                        var written = Lz4BlockDecoder.Decompress(inputSpan, outputSpan);
                        if (written != block.UncompressedSize)
                        {
                            throw new InvalidDataException(
                                $"LZ4 block wrote {written} bytes, expected {block.UncompressedSize}.");
                        }

                        output.Write(outputSpan);
                    }
                    else
                    {
                        Lz4StreamDecoder.Decompress(compressed, output, block.UncompressedSize, cancellationToken);
                    }

                    break;

                case BundleCompression.Lzma:
                    if (compressedBuffer is not null && block.CompressedSize <= compressedBuffer.Length)
                    {
                        compressed.ReadExactly(0, compressedBuffer.AsSpan(0, (int)block.CompressedSize));
                        LzmaBlockDecoder.Decompress(compressedBuffer, (int)block.CompressedSize,
                            block.UncompressedSize, output);
                    }
                    else
                    {
                        LzmaBlockDecoder.Decompress(compressed, block.UncompressedSize, output, cancellationToken);
                    }

                    break;

                case BundleCompression.Zstd:
                    if (compressedBuffer is not null && block.CompressedSize <= compressedBuffer.Length)
                    {
                        compressed.ReadExactly(0, compressedBuffer.AsSpan(0, (int)block.CompressedSize));
                        ZstdBlockDecoder.Decompress(compressedBuffer, (int)block.CompressedSize,
                            block.UncompressedSize, output);
                    }
                    else
                    {
                        ZstdBlockDecoder.Decompress(compressed, block.UncompressedSize, output, cancellationToken);
                    }

                    break;

                case BundleCompression.Lzham:
                    throw new NotSupportedException(LzhamBlockDecoder.UnsupportedMessage);

                default:
                    throw new NotSupportedException($"Block compression {block.Compression} is not implemented.");
            }
        }
    }

    /// <summary>
    /// UnityCN decrypts in place before LZ4, so the block must be resident. The only refusal here
    /// is the CLR array limit, which is a real runtime boundary rather than a data quota.
    /// </summary>
    private static void WriteDecryptedLz4Block(IRandomAccessSource compressed, BundleBlock block, int index,
        UnityCnCipher cipher, Stream output)
    {
        if (block.CompressedSize > Array.MaxLength || block.UncompressedSize > Array.MaxLength)
        {
            throw new SystemCapacityException(
                $"Bundle block {index} is {block.CompressedSize}/{block.UncompressedSize} bytes; " +
                $"the CLR array limit is {Array.MaxLength}.");
        }

        var buffer = new byte[block.CompressedSize];
        compressed.ReadExactly(0, buffer);
        cipher.DecryptBlock(buffer, index);

        var decoded = new byte[block.UncompressedSize];
        var written = Lz4BlockDecoder.Decompress(buffer, decoded);
        if (written != decoded.Length)
        {
            throw new InvalidDataException(
                $"LZ4 block wrote {written} bytes, expected {decoded.Length}.");
        }

        output.Write(decoded);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _source.Dispose();

    }
}
