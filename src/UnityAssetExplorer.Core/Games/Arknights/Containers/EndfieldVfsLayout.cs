// Endfield VFS header/table: AnimeStudio/Crypto/VFSUtils.cs + VFSFile.cs (MIT).
using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using UnityAssetExplorer.Core.Diagnostics;
using UnityAssetExplorer.Core.Formats.Container.Bundle;

using UnityAssetExplorer.Core.IO;
using UnityAssetExplorer.Core.IO.Buffers;

namespace UnityAssetExplorer.Core.Games.Arknights.Containers;

internal sealed record EndfieldVfsHeader(
    uint CompressedBlocksInfoSize, uint UncompressedBlocksInfoSize,
    ulong Size, uint Flags, uint EncFlags, long BlockInfoOffset, long DataOffset);

internal sealed record EndfieldVfsBlock(uint Flags, uint CompressedSize, uint UncompressedSize, uint Extra);
internal sealed record EndfieldVfsNode(string Path, uint Flags, long Offset, long Size);

/// <summary>Explicitly selected Arknights: Endfield live VFS layout.</summary>
internal static class EndfieldVfsLayout
{
    private const uint HeaderMagicA = 0x4A92F0CD;
    private const uint HeaderMagicC = 0xD8B1E637;

    internal static bool HasSignature(IRandomAccessSource source)
    {
        if (source.Length < 8) return false;
        Span<byte> header = stackalloc byte[8];
        source.ReadExactly(0, header);
        var a = BinaryPrimitives.ReadUInt32BigEndian(header);
        var b = BinaryPrimitives.ReadUInt32BigEndian(header[4..]);
        var c1 = 4 * (a ^ HeaderMagicA) & 0xFFFF0000;
        var c2 = BitOperations.RotateRight(a ^ HeaderMagicA, 14);
        return b == (c1 ^ c2 ^ HeaderMagicC);
    }

    internal static EndfieldVfsHeader ReadHeader(IRandomAccessSource source)
    {
        if (!HasSignature(source) || source.Length < 48)
            throw new InvalidDataException("Not an Arknights: Endfield VFS container.");
        var bytes = new byte[48];
        source.ReadExactly(0, bytes);
        var cursor = new ByteCursor(bytes, ByteOrder.BigEndian);
        cursor.Position = 8;

        var compressed2 = cursor.ReadUInt16();
        var flags2 = cursor.ReadUInt32();
        var encFlags = cursor.ReadUInt32();
        var size2 = cursor.ReadUInt32();
        var flags1 = cursor.ReadUInt32();
        var uncompressed1 = cursor.ReadUInt16();
        cursor.ReadUInt32(); // unknown
        var uncompressed2 = cursor.ReadUInt16();
        var size1 = cursor.ReadUInt32();
        var compressed1 = cursor.ReadUInt16();
        cursor.ReadByte(); // unknown

        var compressed = DecodeSize(compressed1, compressed2);
        var uncompressed = DecodeSize(uncompressed1, uncompressed2);
        // The native reader uses ROL64(joined, 14) here (RVA 0x23CBAC8 rotates right by 50,
        // which is the same as rotating left by 14). The older ROR18 form produced the bogus
        // 0xE370... size value and made BlocksInfoAtTheEnd unusable.
        var sizeValue = ((ulong)(size1 ^ size2 ^ 0xDAD76848) << 32) | size2;
        sizeValue = RotateLeft64(sizeValue) ^ 0xA4F1A11747816520UL;
        encFlags ^= flags2;
        var flags = flags1 ^ flags2 ^ 0xA7F49310;

        if (sizeValue > long.MaxValue)
            throw new InvalidDataException("Endfield VFS declared size is not representable.");
        var blockInfoOffset = (flags & 0x80) == 0
            ? (encFlags >= 7 ? 48L : 40L)
            : (long)sizeValue - compressed;
        var dataOffset = encFlags >= 7 ? 48L : 40L;
        if ((flags & 0x80) == 0)
        {
            var blockInfoSize = compressed;
            if ((flags & 0x200) != 0) blockInfoSize = (blockInfoSize + 15) & 0xFFFFFFF0;
            dataOffset = checked(dataOffset + blockInfoSize);
        }

        if (blockInfoOffset < 0 || blockInfoOffset > source.Length ||
            compressed > source.Length - blockInfoOffset)
            throw new InvalidDataException("Endfield VFS blocks-info range is outside the source.");
        if (dataOffset > source.Length)
            throw new InvalidDataException("Endfield VFS data offset is outside the source.");
        return new(compressed, uncompressed, sizeValue, flags, encFlags, blockInfoOffset, dataOffset);
    }

    internal static (EndfieldVfsBlock[] Blocks, EndfieldVfsNode[] Nodes) ReadTables(ReadOnlySpan<byte> blocksInfo,
        CancellationToken cancellationToken = default)
    {
        var cursor = new ByteCursor(blocksInfo, ByteOrder.BigEndian);

        var rawBlocks = BinaryPrimitives.ReadUInt32LittleEndian(cursor.ReadBytes(4));
        var encodedBlocks = BinaryPrimitives.ReverseEndianness(rawBlocks ^ 0x8A7BF723);
        var blockLow = (ushort)encodedBlocks;
        var blockHigh = (ushort)(encodedBlocks >> 16);
        var blockCount = ((uint)(blockLow ^ blockHigh) << 16) | blockLow;
        blockCount = BitOperations.RotateRight(blockCount, 18) ^ 0x91CE0A4F;
        if (blockCount > cursor.Remaining / 10)
            throw new InvalidDataException($"Endfield VFS block count {blockCount} exceeds its table.");
        if (blockCount > Array.MaxLength)
            throw new SystemCapacityException(
                $"Endfield VFS block count {blockCount} exceeds the CLR array limit {Array.MaxLength}.");

        var blocks = new EndfieldVfsBlock[blockCount];
        for (var i = 0; i < blocks.Length; i++)
        {
            if ((i & 1023) == 0) cancellationToken.ThrowIfCancellationRequested();
            var a = cursor.ReadUInt16();
            var b = cursor.ReadUInt16();
            var c = cursor.ReadUInt16();
            var enc = (ushort)(cursor.ReadUInt16() ^ 0x9CD6);
            var d = cursor.ReadUInt16();
            var a0 = (byte)enc;
            var a1 = (byte)(enc >> 8);
            var flagPart = (ushort)(((a0 ^ a1) << 8) | a0);
            var flags = (ushort)(c ^ RotateLeft16(flagPart) ^ 0x523F);
            var uncompressed = DecodeSize(a, c);
            var compressed = DecodeSize(b, d);
            // 1.7.2 protected blocks carry one extra uint32 in the index. Its data area is an
            // encrypted block that cannot be decoded offline; skipping the field keeps the
            // following block entries and the directory table aligned.
            uint extra = 0;
            if ((flags & 0x80) != 0)
            {
                if (cursor.Remaining < 4)
                    throw new InvalidDataException($"Endfield VFS block {i} is truncated before its protected-block field.");
                extra = cursor.ReadUInt32();
            }

            blocks[i] = new(flags, compressed, uncompressed, extra);
        }

        var rawNodes = BinaryPrimitives.ReadUInt32LittleEndian(cursor.ReadBytes(4));
        var encodedNodes = BinaryPrimitives.ReverseEndianness(rawNodes ^ 0x5DE50A6B);
        var nodeLow = (ushort)encodedNodes;
        var nodeHigh = (ushort)(encodedNodes >> 16);
        var nodeCount = ((uint)(nodeLow ^ nodeHigh) << 16) | nodeLow;
        nodeCount = BitOperations.RotateRight(nodeCount, 18) ^ 0xE4C1D9F2;
        if (nodeCount > cursor.Remaining / 21)
            throw new InvalidDataException($"Endfield VFS node count {nodeCount} exceeds its table.");
        if (nodeCount > Array.MaxLength)
            throw new SystemCapacityException(
                $"Endfield VFS node count {nodeCount} exceeds the CLR array limit {Array.MaxLength}.");

        var nodes = new EndfieldVfsNode[nodeCount];
        Span<byte> decodedName = stackalloc byte[65];
        for (var i = 0; i < nodes.Length; i++)
        {
            if ((i & 1023) == 0) cancellationToken.ThrowIfCancellationRequested();
            var a = cursor.ReadUInt32() ^ 0x8E06A9F8;
            var b = cursor.ReadUInt32();
            var c = cursor.ReadUInt32();
            var d = cursor.ReadUInt32();
            // The name is a variable-length byte run terminated by 0 (at most 64 bytes). Reading a
            // fixed 64-byte lane would consume padding the format never wrote and shift every field
            // after it; the reference stops at the first 0 and leaves the rest unread.
            var length = 0;
            while (cursor.Remaining > 0 && length < decodedName.Length)
            {
                var value = cursor.ReadByte();
                if (value == 0) break;
                // The key is the byte's position in the name; index before incrementing, because
                // `decodedName[length++]` would evaluate the right-hand side after the ++ and
                // shift every character by one position's key ("CAB-" would decode as "BBC*").
                var position = length;
                decodedName[length++] = (byte)(value ^ (byte)(position ^ 0x97));
            }

            if (length == decodedName.Length && cursor.Remaining > 0)
            {
                // A full 64-byte lane without a terminator cannot be a name; refuse rather than
                // letting the following fields shift silently.
                throw new InvalidDataException($"Endfield VFS node {i} has no null terminator in its name field.");
            }

            var name = Encoding.ASCII.GetString(decodedName[..length]);
            var e = cursor.ReadUInt32();

            var a0 = (ushort)a;
            var a1 = (ushort)(a >> 16);
            var flagPart = ((uint)(a1 ^ a0) << 16) | a0;
            var flags = BitOperations.RotateRight(flagPart, 18) ^ 0xF13927C4 ^ b;
            var offset = RotateLeft64(((ulong)(d ^ c ^ 0xDAD76848) << 32) | c) ^ 0xA4F1A11747816520UL;
            var size = RotateLeft64(((ulong)(b ^ e ^ 0xDAD76848) << 32) | e) ^ 0xA4F1A11747816520UL;
            if (offset > long.MaxValue || size > long.MaxValue)
                throw new InvalidDataException($"Endfield VFS node '{name}' has an unrepresentable range.");
            nodes[i] = new(name, flags, (long)offset, (long)size);
        }

        return (blocks, nodes);
    }

    private static uint DecodeSize(ushort left, ushort right)
    {
        var value = ((uint)(left ^ right ^ 0xA121) << 16) | right;
        return BitOperations.RotateRight(value, 18) ^ 0xF74324EE;
    }

    private static ushort RotateLeft16(ushort value) => (ushort)((value << 14) | (value >> 2));

    private static ulong RotateLeft64(ulong value) => (value << 14) | (value >> 50);
}
