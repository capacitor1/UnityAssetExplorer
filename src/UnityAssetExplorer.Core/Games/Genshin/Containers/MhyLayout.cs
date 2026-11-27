// Legacy GI Live mhy0/mhy1 table: AnimeStudio/MhyFile.cs (MIT).
using System.Buffers.Binary;
using System.Text;
using UnityAssetExplorer.Core.Diagnostics;
using UnityAssetExplorer.Core.Formats.Container.Bundle;
using UnityAssetExplorer.Core.Games.Genshin.Crypto;
using UnityAssetExplorer.Core.IO;
using UnityAssetExplorer.Core.IO.Buffers;

namespace UnityAssetExplorer.Core.Games.Genshin.Containers;

internal sealed record MhyBlock(uint CompressedSize, uint UncompressedSize);
internal sealed record MhyNode(string Path, uint Flags, long Offset, long Size);

internal sealed record MhyLayout(
    string Signature, long DataOffset, long InputLength, bool IsOodle,
    int BlockPrefixSize, int BlockScrambleSize, MhyBlock[] Blocks, MhyNode[] Nodes);

internal static class MhyLayoutReader
{
    private const int PathFieldSize = 0x105;

    internal static bool HasSignature(IRandomAccessSource source)
    {
        if (source.Length < 4) return false;
        Span<byte> signature = stackalloc byte[4];
        source.ReadExactly(0, signature);
        return signature.SequenceEqual("mhy0"u8) || signature.SequenceEqual("mhy1"u8);
    }

    internal static MhyLayout Read(IRandomAccessSource source, IBundleBlockDecoder? oodle = null,
        CancellationToken cancellationToken = default)
    {
        if (source.Length < 8) throw new InvalidDataException("Mhy header is truncated.");
        Span<byte> head = stackalloc byte[8];
        source.ReadExactly(0, head);
        var signature = Encoding.ASCII.GetString(head[..4]);
        var blocksInfoSize = (int)BinaryPrimitives.ReadUInt32LittleEndian(head[4..]);
        if (blocksInfoSize <= 0 || blocksInfoSize > source.Length - 8)
            throw new InvalidDataException($"Mhy blocks-info size {blocksInfoSize} is outside the source.");

        var blocksInfo = new byte[blocksInfoSize];
        source.ReadExactly(8, blocksInfo);
        var isMhy0 = signature == "mhy0";
        var tables = GenshinLiveLegacyTables.Instance;
        Descramble(blocksInfo, Math.Min(blocksInfoSize, isMhy0 ? 0x39 : 128), 0x1C, tables);

        var cursor = new ByteCursor(blocksInfo, ByteOrder.LittleEndian);
        cursor.Position = isMhy0 ? 32 : 48;
        var uncompressedBlocksInfoSize = ReadMhyUInt(ref cursor);
        if (uncompressedBlocksInfoSize > Array.MaxLength)
            throw new SystemCapacityException(
                $"Mhy blocks-info output size {uncompressedBlocksInfoSize} exceeds the CLR array limit.");
        var compressedBlocksInfo = cursor.ReadBytes(cursor.Remaining);
        var isOodle = compressedBlocksInfo.Length > 0 && compressedBlocksInfo[0] == 0x8C;
        var decodedBlocksInfo = new byte[(int)uncompressedBlocksInfoSize];
        if (isOodle)
        {
            if (oodle is null)
                throw new NotSupportedException("Oodle-compressed legacy Mhy blocks-info needs an Oodle decoder.");
            // ReadBytes already produced an owned array; MemorySource takes it without another copy.
            using var compressedSource = new MemorySource(compressedBlocksInfo.ToArray(),
                compressedBlocksInfo.Length, source.Name + "[mhy-blocks-info]");
            using var destination = new MemoryStream(decodedBlocksInfo);
            oodle.Decode(compressedSource, destination, decodedBlocksInfo.Length, cancellationToken);
            if (destination.Length != decodedBlocksInfo.Length)
                throw new InvalidDataException(
                    $"Mhy blocks-info decoder wrote {destination.Length} bytes, expected {decodedBlocksInfo.Length}.");
        }
        else
        {
            var written = Lz4BlockDecoder.Decompress(compressedBlocksInfo, decodedBlocksInfo);
            if (written != decodedBlocksInfo.Length)
                throw new InvalidDataException($"Mhy blocks-info wrote {written} bytes, expected {decodedBlocksInfo.Length}.");
        }

        cursor = new ByteCursor(decodedBlocksInfo, ByteOrder.LittleEndian);
        var nodeCount = ReadMhyInt(ref cursor);
        if (nodeCount < 0 || nodeCount > cursor.Remaining / (PathFieldSize + 1 + 6 + 7))
            throw new InvalidDataException($"Mhy node count {nodeCount} is invalid for its table.");
        var nodes = new MhyNode[nodeCount];
        for (var i = 0; i < nodeCount; i++)
        {
            if ((i & 1023) == 0) cancellationToken.ThrowIfCancellationRequested();
            var path = ReadMhyString(ref cursor);
            var flags = cursor.ReadBoolean() ? 4u : 0u;
            var offset = ReadMhyInt(ref cursor);
            var size = ReadMhyUInt(ref cursor);
            if (offset < 0)
                throw new InvalidDataException($"Mhy node '{path}' has an invalid range.");
            nodes[i] = new(path, flags, offset, size);
        }

        var blockCount = ReadMhyInt(ref cursor);
        if (blockCount < 0 || blockCount > cursor.Remaining / (6 + 7))
            throw new InvalidDataException($"Mhy block count {blockCount} is invalid for its table.");
        var blocks = new MhyBlock[blockCount];
        for (var i = 0; i < blockCount; i++)
        {
            if ((i & 1023) == 0) cancellationToken.ThrowIfCancellationRequested();
            var compressed = ReadMhyInt(ref cursor);
            var uncompressed = ReadMhyUInt(ref cursor);
            if (compressed < 0) throw new InvalidDataException($"Mhy block {i} has a negative compressed size.");
            blocks[i] = new((uint)compressed, uncompressed);
        }

        var decodedLength = blocks.Sum(static block => (long)block.UncompressedSize);
        foreach (var node in nodes)
        {
            if (node.Offset > decodedLength || node.Size > decodedLength - node.Offset)
                throw new InvalidDataException($"Mhy node '{node.Path}' range is outside the decoded blocks.");
        }

        var declaredSize = checked(8L + blocksInfoSize + SumDeclaredSizes(blocks));
        if (declaredSize > source.Length)
            throw new InvalidDataException($"Mhy declared size {declaredSize} exceeds source length {source.Length}.");
        var inputLength = ConsumeZeroPadding(source, declaredSize);
        var prefix = isMhy0 ? 12 : 28;
        var scramble = isMhy0 ? 0x21 : 128;
        return new(signature, 8 + blocksInfoSize, inputLength, isOodle, prefix, scramble, blocks, nodes);
    }

    private static long SumDeclaredSizes(ReadOnlySpan<MhyBlock> blocks)
    {
        long total = 0;
        try
        {
            foreach (var block in blocks)
            {
                total = checked(total + block.CompressedSize);
            }

            return total;
        }
        catch (OverflowException ex)
        {
            throw new InvalidDataException("Mhy declared compressed total exceeds Int64.", ex);
        }
    }

    internal static void Descramble(Span<byte> input, int blockSize, int entrySize)
        => Descramble(input, blockSize, entrySize, GenshinLiveLegacyTables.Instance);

    private static void Descramble(Span<byte> input, int blockSize, int entrySize,
        GenshinLiveLegacyTables tables)
    {
        if (input.Length < 8) throw new InvalidDataException("Mhy scrambled block is too short.");
        blockSize = Math.Min(blockSize, input.Length);
        var roundedEntrySize = (entrySize + 0xF) / 0x10 * 0x10;
        for (var i = 0; i < roundedEntrySize; i += 0x10)
        {
            // Every chunk starts at i+4 and reads up to 0x10 bytes; a short block must shrink the
            // chunk instead of running past the end of the span.
            var available = Math.Min(input.Length - 4 - i, 0x10);
            if (available <= 0) break;
            DescrambleChunk(input.Slice(i + 4, available), tables);
        }

        for (var i = 0; i < 4; i++) input[i] ^= input[i + 4];

        var finished = false;
        var currentEntry = roundedEntrySize + 4;
        while (currentEntry < blockSize && !finished)
        {
            for (var i = 0; i < entrySize; i++)
            {
                input[i + currentEntry] ^= input[i + 4];
                if (i + currentEntry >= blockSize - 1)
                {
                    finished = true;
                    break;
                }
            }

            currentEntry += entrySize;
        }
    }

    private static void DescrambleChunk(Span<byte> input, GenshinLiveLegacyTables tables)
    {
        if (input.IsEmpty) return;
        Span<byte> vector = stackalloc byte[input.Length];
        var shiftRow = tables["mhyShiftRow"];
        var keys = tables["mhyKey"];
        var multipliers = tables["mhyMul"];
        var box = tables["sBox"];
        for (var round = 0; round < 3; round++)
        {
            for (var j = 0; j < input.Length; j++)
            {
                var k = shiftRow[(2 - round) * 0x10 + j];
                var index = j & 7;
                vector[j] = (byte)(keys[index] ^
                    box[(j & 3) * 0x100 + Multiply(multipliers[index], input[k % input.Length])]);
            }

            vector.CopyTo(input);
        }
    }

    private static byte Multiply(byte a, byte b)
    {
        byte result = 0;
        while (b != 0)
        {
            if ((b & 1) != 0) result ^= a;
            a = (byte)((a << 1) ^ ((a & 0x80) != 0 ? 0x1B : 0));
            b >>= 1;
        }

        return result;
    }

    private static int ReadMhyInt(ref ByteCursor cursor)
    {
        var b = cursor.ReadBytes(6);
        return b[2] | (b[4] << 8) | (b[0] << 0x10) | (b[5] << 0x18);
    }

    private static uint ReadMhyUInt(ref ByteCursor cursor)
    {
        var b = cursor.ReadBytes(7);
        return (uint)(b[1] | (b[6] << 8) | (b[3] << 0x10) | (b[2] << 0x18));
    }

    private static string ReadMhyString(ref ByteCursor cursor)
    {
        var start = cursor.Position;
        var bytes = cursor.ReadBytes(Math.Min(cursor.Remaining, PathFieldSize));
        var end = bytes.IndexOf((byte)0);
        if (end < 0) throw new InvalidDataException("Mhy node path is not null-terminated in its fixed field.");
        cursor.Position = checked(start + PathFieldSize);
        return Encoding.UTF8.GetString(bytes[..end]);
    }

    private static long ConsumeZeroPadding(IRandomAccessSource source, long declaredSize)
    {
        var offset = declaredSize;
        Span<byte> buffer = stackalloc byte[256];
        while (offset < source.Length)
        {
            var count = (int)Math.Min(buffer.Length, source.Length - offset);
            source.ReadExactly(offset, buffer[..count]);
            var nonzero = buffer[..count].IndexOfAnyExcept((byte)0);
            if (nonzero >= 0) return offset + nonzero;
            offset += count;
        }

        return source.Length;
    }
}
