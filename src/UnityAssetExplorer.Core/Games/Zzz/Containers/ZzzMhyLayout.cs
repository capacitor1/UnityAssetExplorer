// mhynewec header/entry scramble: AnimeStudio/MhyFile.cs (MIT). See THIRD-PARTY-NOTICES.md.
using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using UnityAssetExplorer.Core.Diagnostics;
using UnityAssetExplorer.Core.Formats.Container.Bundle;
using UnityAssetExplorer.Core.Games.Zzz.Crypto;
using UnityAssetExplorer.Core.IO;
using UnityAssetExplorer.Core.IO.Buffers;

namespace UnityAssetExplorer.Core.Games.Zzz.Containers;

internal sealed record ZzzMhyBlock(uint CompressedSize, uint UncompressedSize);
internal sealed record ZzzMhyNode(string Path, uint Flags, long Offset, long Size);

internal sealed record ZzzMhyLayout(
    string Signature, long DataOffset, long InputLength, bool IsOodle,
    int BlockPrefixSize, int BlockScrambleSize, ZzzMhyBlock[] Blocks, ZzzMhyNode[] Nodes);

/// <summary>
/// ZZZ's mhy0/mhy1 table. The outer signature is shared with legacy GI Live, but the
/// header and entry payload use the <c>mhynewec</c> AES/RC4 transform instead of the GI
/// S-box chain, so this reader is selected only by the ZZZ plugin.
/// </summary>
internal static class ZzzMhyLayoutReader
{
    private const int PathFieldSize = 0x105;
    private const int MaxScramblePrefix = 128;

    internal static bool HasSignature(IRandomAccessSource source)
    {
        if (source.Length < 4) return false;
        Span<byte> signature = stackalloc byte[4];
        source.ReadExactly(0, signature);
        return signature.SequenceEqual("mhy0"u8) || signature.SequenceEqual("mhy1"u8);
    }

    internal static ZzzMhyLayout Read(IRandomAccessSource source, IBundleBlockDecoder? oodle = null,
        CancellationToken cancellationToken = default)
    {
        if (source.Length < 8) throw new InvalidDataException("ZZZ mhy header is truncated.");
        Span<byte> head = stackalloc byte[8];
        source.ReadExactly(0, head);
        var signature = Encoding.ASCII.GetString(head[..4]);
        var blocksInfoSize = (int)BinaryPrimitives.ReadUInt32LittleEndian(head[4..]);
        if (blocksInfoSize <= 0 || blocksInfoSize > source.Length - 8)
            throw new InvalidDataException($"ZZZ mhy blocks-info size {blocksInfoSize} is outside the source.");

        var blocksInfo = new byte[blocksInfoSize];
        source.ReadExactly(8, blocksInfo);
        var isMhy0 = signature == "mhy0";
        var headerScrambleSize = isMhy0 ? 0x39 : MaxScramblePrefix;
        var entryScrambleSize = isMhy0 ? 0x21 : MaxScramblePrefix;
        Descramble(blocksInfo, Min(blocksInfoSize, headerScrambleSize), isMhy0 ? 0x1C : 28,
            cancellationToken);

        var cursor = new ByteCursor(blocksInfo, ByteOrder.LittleEndian);
        cursor.Position = isMhy0 ? 32 : 48;
        var uncompressedBlocksInfoSize = ReadMhyUInt(ref cursor);
        if (uncompressedBlocksInfoSize > Array.MaxLength)
            throw new SystemCapacityException(
                $"ZZZ mhy blocks-info output size {uncompressedBlocksInfoSize} exceeds the CLR array limit.");
        var compressedBlocksInfo = cursor.ReadBytes(cursor.Remaining);
        if (compressedBlocksInfo.Length == 0)
            throw new InvalidDataException("ZZZ mhy blocks-info payload is empty.");
        var isOodle = compressedBlocksInfo[0] == 0x8C;
        var decodedBlocksInfo = new byte[(int)uncompressedBlocksInfoSize];
        if (isOodle)
        {
            if (oodle is null)
                throw new NotSupportedException("ZZZ mhy blocks-info needs an explicitly registered Oodle decoder.");
            // ReadBytes already produced an owned array; MemorySource takes it without another copy.
            using var compressedSource = new MemorySource(compressedBlocksInfo.ToArray(),
                compressedBlocksInfo.Length, source.Name + "[zzz-mhy-blocks-info]");
            using var destination = new MemoryStream(decodedBlocksInfo);
            oodle.Decode(compressedSource, destination, decodedBlocksInfo.Length, cancellationToken);
            if (destination.Length != decodedBlocksInfo.Length)
                throw new InvalidDataException(
                    $"ZZZ mhy blocks-info decoder wrote {destination.Length} bytes, expected {decodedBlocksInfo.Length}.");
        }
        else
        {
            var written = Lz4BlockDecoder.Decompress(compressedBlocksInfo, decodedBlocksInfo);
            if (written != decodedBlocksInfo.Length)
                throw new InvalidDataException(
                    $"ZZZ mhy blocks-info wrote {written} bytes, expected {decodedBlocksInfo.Length}.");
        }

        cursor = new ByteCursor(decodedBlocksInfo, ByteOrder.LittleEndian);
        var nodeCount = ReadMhyInt(ref cursor);
        if (nodeCount < 0 || nodeCount > cursor.Remaining / (PathFieldSize + 1 + 6 + 7))
            throw new InvalidDataException($"ZZZ mhy node count {nodeCount} is invalid for its table.");
        var nodes = new ZzzMhyNode[nodeCount];
        for (var i = 0; i < nodeCount; i++)
        {
            if ((i & 1023) == 0) cancellationToken.ThrowIfCancellationRequested();
            var path = ReadMhyString(ref cursor);
            var flags = cursor.ReadBoolean() ? 4u : 0u;
            var offset = ReadMhyInt(ref cursor);
            var size = ReadMhyUInt(ref cursor);
            if (offset < 0) throw new InvalidDataException($"ZZZ mhy node '{path}' has a negative offset.");
            nodes[i] = new(path, flags, offset, size);
        }

        var blockCount = ReadMhyInt(ref cursor);
        if (blockCount < 0 || blockCount > cursor.Remaining / (6 + 7))
            throw new InvalidDataException($"ZZZ mhy block count {blockCount} is invalid for its table.");
        var blocks = new ZzzMhyBlock[blockCount];
        for (var i = 0; i < blockCount; i++)
        {
            if ((i & 1023) == 0) cancellationToken.ThrowIfCancellationRequested();
            var compressed = ReadMhyInt(ref cursor);
            var uncompressed = ReadMhyUInt(ref cursor);
            if (compressed < 0) throw new InvalidDataException($"ZZZ mhy block {i} has a negative compressed size.");
            blocks[i] = new((uint)compressed, uncompressed);
        }

        var decodedLength = SumDecodedSizes(blocks);
        foreach (var node in nodes)
        {
            if (node.Offset > decodedLength || node.Size > decodedLength - node.Offset)
                throw new InvalidDataException($"ZZZ mhy node '{node.Path}' range is outside the decoded blocks.");
        }

        var declaredSize = checked(8L + blocksInfoSize + SumDeclaredSizes(blocks));
        if (declaredSize > source.Length)
            throw new InvalidDataException($"ZZZ mhy declared size {declaredSize} exceeds source length {source.Length}.");
        var inputLength = ConsumeZeroPadding(source, declaredSize);
        return new(signature, 8 + blocksInfoSize, inputLength, isOodle,
            isMhy0 ? 12 : 28, entryScrambleSize, blocks, nodes);
    }

    private static long SumDeclaredSizes(ReadOnlySpan<ZzzMhyBlock> blocks)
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
            throw new InvalidDataException("ZZZ mhy declared compressed total exceeds Int64.", ex);
        }
    }

    private static long SumDecodedSizes(ReadOnlySpan<ZzzMhyBlock> blocks)
    {
        long total = 0;
        try
        {
            foreach (var block in blocks) total = checked(total + block.UncompressedSize);
            return total;
        }
        catch (OverflowException ex)
        {
            throw new InvalidDataException("ZZZ mhy declared uncompressed total exceeds Int64.", ex);
        }
    }

    /// <summary>Descrambles an mhynewec header or entry prefix in place.</summary>
    internal static void Descramble(Span<byte> input, int blockSize, int entrySize,
        CancellationToken cancellationToken = default)
    {
        if (input.Length < 20)
            throw new InvalidDataException("ZZZ mhynewec header/entry block is too short.");
        blockSize = Math.Min(blockSize, input.Length);
        var roundedEntrySize = (entrySize + 0xF) / 0x10 * 0x10;
        var tables = ZzzMhyTables.Instance;

        cancellationToken.ThrowIfCancellationRequested();
        DescrambleChunk(input.Slice(4, 16), tables);
        // The signature is an ASCII tag; UTF8 would replace malformed bytes and hide the cause.
        var signature = Encoding.ASCII.GetString(input.Slice(4, 8));
        if (signature != "mhynewec")
            throw new InvalidDataException($"ZZZ mhy signature '{signature}' is not mhynewec.");
        if (blockSize <= 35) return;
        // The AES seed/data lanes live at 20..36; prove they exist before slicing them.
        if (input.Length < 36)
            throw new InvalidDataException("ZZZ mhynewec header/entry AES block is truncated.");

        DescrambleChunk(input.Slice(20, 16), tables);
        Span<byte> seed = stackalloc byte[16];
        input.Slice(0, 16).CopyTo(seed);
        Span<byte> data = stackalloc byte[16];
        Span<byte> encrypted = stackalloc byte[16];
        input.Slice(20, 16).CopyTo(data);
        using (var aes = Aes.Create())
        {
            aes.Key = seed.ToArray();
            aes.EncryptEcb(data, encrypted, PaddingMode.None);
        }

        encrypted.CopyTo(input.Slice(20, 16));
        for (var i = 0; i < 4; i++) input[i] ^= encrypted[i];

        var rc4Start = 20 + roundedEntrySize;
        if (rc4Start < blockSize)
            Rc4(input.Slice(rc4Start, blockSize - rc4Start), input.Slice(20, 8), input.Slice(28, 8), tables);
    }

    private static void DescrambleChunk(Span<byte> input, ZzzMhyTables tables)
    {
        Span<byte> vector = stackalloc byte[16];
        if (input.Length > vector.Length)
            throw new InvalidDataException("ZZZ mhy chunk is longer than the protocol's 16-byte lane.");
        vector = vector[..input.Length];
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

    private static void Rc4(Span<byte> data, ReadOnlySpan<byte> key, ReadOnlySpan<byte> operation,
        ZzzMhyTables tables)
    {
        Span<byte> s = stackalloc byte[256];
        tables["rc4Key"].CopyTo(s);
        Span<byte> t = stackalloc byte[256];
        for (var i = 0; i < t.Length; i++) t[i] = key[i % key.Length];
        for (int i = 0, j = 0; i < 256; i++)
        {
            j = (j + s[i] + t[i]) & 0xFF;
            (s[i], s[j]) = (s[j], s[i]);
        }

        for (int n = 0, i = 0, j = 0; n < data.Length; n++)
        {
            i = (i + 1) & 0xFF;
            j = (j + s[i]) & 0xFF;
            (s[i], s[j]) = (s[j], s[i]);
            var k = s[(s[j] + s[i]) & 0xFF];
            switch (operation[i % operation.Length] % 3)
            {
                case 0: data[n] ^= k; break;
                case 1: data[n] -= k; break;
                default: data[n] += k; break;
            }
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
        if (end < 0) throw new InvalidDataException("ZZZ mhy node path is not null-terminated in its fixed field.");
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

    private static int Min(int a, int b) => a < b ? a : b;
}
