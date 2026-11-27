// Blb3 relative tables and cumulative block ends: AnimeStudio/BlbFile.cs (MIT).
using UnityAssetExplorer.Core.Diagnostics;
using UnityAssetExplorer.Core.Formats.Container.Bundle;
using UnityAssetExplorer.Core.Games.Genshin.Crypto;
using UnityAssetExplorer.Core.IO;
using UnityAssetExplorer.Core.IO.Buffers;

namespace UnityAssetExplorer.Core.Games.Genshin.Containers;

internal sealed record Blb3Block(long Offset, uint CompressedSize, uint UncompressedSize, byte Compression);

/// <summary>Read-only private container layout. Offsets remain 64-bit; no decrypted whole-header copy.</summary>
internal sealed record Blb3Layout(long Size, uint PrefixVersion, long DataOffset, int BlobOffset, uint BlobSize,
    byte Compression, byte BlockExponent, byte[] Seed, Blb3Block[] Blocks, BundleNode[] Nodes)
{
    internal static bool HasSignature(IRandomAccessSource source)
    {
        if (source.Length < 4) return false;
        Span<byte> bytes = stackalloc byte[4]; source.ReadExactly(0, bytes);
        return bytes.SequenceEqual("Blb\x03"u8);
    }

    internal static Blb3Layout Read(IRandomAccessSource source, CancellationToken cancellationToken = default)
    {
        if (!HasSignature(source)) throw new InvalidDataException("Not a Blb3 container.");
        var prefix = new SourceCursor(source, 0, source.Length, cancellationToken: cancellationToken);
        prefix.Skip(4); var headerSize = prefix.ReadUInt32(); var prefixVersion = prefix.ReadUInt32();
        var seed = prefix.ReadBytes(16);
        if (headerSize < 56 || headerSize > prefix.Remaining)
            throw new InvalidDataException("Blb3 metadata does not contain its fixed header.");
        // The decrypted header is a bounded prefix transform target; it is never a whole-file copy.
        if (headerSize > Array.MaxLength)
            throw new SystemCapacityException(
                $"Blb3 metadata is {headerSize} bytes; the CLR array limit is {Array.MaxLength}.");
        var encrypted = prefix.ReadSlice(headerSize);
        var decoded = new Blb3PrefixTransform(seed).Wrap(encrypted);
        var cursor = new SourceCursor(decoded, 0, decoded.Length,
            bufferSize: (int)Math.Min(decoded.Length, 32 << 10), cancellationToken: cancellationToken);
        var declaredSize = cursor.ReadUInt32(); var lastSize = cursor.ReadUInt32();
        cursor.Skip(4); var blobOffset = cursor.ReadInt32(); var blobSize = cursor.ReadUInt32();
        var compression = cursor.ReadByte(); var exponent = cursor.ReadByte(); cursor.Align(4);
        if (exponent >= 32) throw new InvalidDataException("Blb3 block-size exponent cannot be represented by its UInt32 size field.");
        var blockSize = 1u << exponent;
        var blockCount = cursor.ReadInt32(); var nodeCount = cursor.ReadInt32();
        var blocksOffset = Relative(cursor); var nodesOffset = Relative(cursor); var flagsOffset = Relative(cursor);
        // Relative() only proves the pointer stays inside the decoded header; the tables themselves
        // must also fit inside it, so every offset is validated against the same header window.
        ValidateTable(blocksOffset, blockCount, 4, headerSize);
        ValidateTable(nodesOffset, nodeCount, 16, headerSize);
        ValidateTable(flagsOffset, (nodeCount + 31L) / 32, 4, headerSize);
        var blocks = new Blb3Block[ArrayCapacity.Length(blockCount)];
        cursor.Position = blocksOffset; uint previous = 0; long uncompressedTotal = 0;
        for (var i = 0; i < blocks.Length; i++)
        {
            var cumulative = cursor.ReadUInt32();
            if (cumulative < previous) throw new InvalidDataException("Blb3 cumulative block ends are decreasing.");
            var compressedSize = cumulative - previous;
            var decodedSize = i == blocks.Length - 1 ? lastSize : blockSize;
            var kind = i != 0 && compressedSize == decodedSize ? (byte)0 : compression;
            blocks[i] = new(previous, compressedSize, decodedSize, kind);
            previous = cumulative;
            try
            {
                uncompressedTotal = checked(uncompressedTotal + decodedSize);
            }
            catch (OverflowException ex)
            {
                throw new InvalidDataException("Blb3 uncompressed total exceeds Int64.", ex);
            }
        }
        var dataOffset = 28L + headerSize;
        if (declaredSize < dataOffset || declaredSize > source.Length || previous > declaredSize - dataOffset)
            throw new InvalidDataException("Blb3 declared size/block ranges exceed the input container.");
        var nodes = new BundleNode[ArrayCapacity.Length(nodeCount)];
        cursor.Position = nodesOffset;
        for (var i = 0; i < nodes.Length; i++)
        {
            var offset = cursor.ReadInt32(); var size = cursor.ReadInt32(); var pathOffset = Relative(cursor);
            SourceGuard.ValidateRange(offset, size, uncompressedTotal);
            var saved = cursor.Position;
            cursor.Position = flagsOffset + (i / 32L) * 4; var flags = cursor.ReadUInt32();
            cursor.Position = pathOffset; var path = cursor.ReadStringToNull(); cursor.Position = saved;
            nodes[i] = new(offset, size, ((flags >> (i & 31)) & 1) != 0 ? 4u : 0, path);
        }
        return new(declaredSize, prefixVersion, dataOffset, blobOffset, blobSize, compression, exponent, seed, blocks, nodes);
    }

    private static long Relative(SourceCursor cursor)
    {
        var start = cursor.Position; var target = checked(start + cursor.ReadInt64());
        if (target < 0 || target > cursor.Length) throw new InvalidDataException($"Blb3 relative pointer at 0x{start:X} exceeds metadata.");
        return target;
    }
    private static void ValidateTable(long offset, long count, long stride, long length)
    {
        if (count < 0 || offset < 0 || offset > length || count > (length - offset) / stride)
            throw new InvalidDataException("Blb3 table count/range does not fit its metadata.");
    }
}
