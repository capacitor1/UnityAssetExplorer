// Endfield VFS container: AnimeStudio/VFSFile.cs + Crypto/VFSUtils.cs (MIT).
using System.Buffers;
using UnityAssetExplorer.Core.Diagnostics;
using UnityAssetExplorer.Core.Formats.Container;
using UnityAssetExplorer.Core.Formats.Container.Bundle;
using UnityAssetExplorer.Core.Games.Arknights.Crypto;
using UnityAssetExplorer.Core.IO;
using UnityAssetExplorer.Core.IO.Cache;

namespace UnityAssetExplorer.Core.Games.Arknights.Containers;

/// <summary>Arknights: Endfield live <c>.chk</c> VFS container, selected by the plugin only.</summary>
public sealed class EndfieldVfsContainerHandler : IConcatenatedContainerHandler
{
    public string Name => "enc.arknights.endfield.vfs";

    public bool CanOpen(IRandomAccessSource source) => EndfieldVfsLayout.HasSignature(source);

    private sealed record Description(EndfieldVfsHeader Header, EndfieldVfsBlock[] Blocks,
        EndfieldVfsNode[] Nodes, long InputLength, long DecodedLength);

    private static Description ReadDescription(IRandomAccessSource source,
        CancellationToken cancellationToken = default)
    {
        var header = EndfieldVfsLayout.ReadHeader(source);

        // The table sizes are declared by the format; only the CLR array limit can reject them.
        if (header.CompressedBlocksInfoSize > Array.MaxLength || header.UncompressedBlocksInfoSize > Array.MaxLength)
            throw new SystemCapacityException(
                $"Endfield VFS blocks-info {header.UncompressedBlocksInfoSize}/{header.CompressedBlocksInfoSize} bytes exceeds the CLR array limit {Array.MaxLength}.");
        var blocksInfo = new byte[header.CompressedBlocksInfoSize];
        source.ReadExactly(header.BlockInfoOffset, blocksInfo);
        var cipher = VfsAesTransform.CreateDefault();
        var compression = header.Flags & 0x3F;
        if (compression != 0) cipher.DecryptBlock(blocksInfo);
        var tableBytes = new byte[header.UncompressedBlocksInfoSize];
        if (compression != 0)
        {
            var written = Lz4BlockDecoder.Decompress(blocksInfo, tableBytes);
            if (written != tableBytes.Length)
                throw new InvalidDataException($"Endfield VFS blocks-info wrote {written} bytes, expected {tableBytes.Length}.");
        }
        else
        {
            if (blocksInfo.Length != tableBytes.Length)
                throw new InvalidDataException("Uncompressed Endfield VFS blocks-info length differs from its declaration.");
            blocksInfo.CopyTo(tableBytes, 0);
        }

        var (blocks, nodes) = EndfieldVfsLayout.ReadTables(tableBytes, cancellationToken);
        foreach (var node in nodes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (node.Offset < 0 || node.Size < 0)
                throw new InvalidDataException($"Endfield VFS node '{node.Path}' has a negative range.");
        }

        // Both totals are summed in one pass; a total that cannot fit Int64 is invalid input.
        long decodedLength = 0, compressedLength = 0;
        try
        {
            foreach (var block in blocks)
            {
                decodedLength = checked(decodedLength + block.UncompressedSize);
                compressedLength = checked(compressedLength + block.CompressedSize);
            }
        }
        catch (OverflowException ex)
        {
            throw new InvalidDataException("Endfield VFS declared block totals exceed Int64.", ex);
        }
        var inputLength = checked(header.DataOffset + compressedLength);
        // BlocksInfoAtTheEnd places the table after the block payload; accept the larger of the
        // two computed ends so the next concatenated VFS starts at the real boundary.
        if ((header.Flags & 0x80) != 0)
            inputLength = Math.Max(inputLength, checked(header.BlockInfoOffset + header.CompressedBlocksInfoSize));
        if (inputLength <= 0 || inputLength > source.Length)
            throw new InvalidDataException($"Endfield VFS input length {inputLength} is outside the source.");
        return new(header, blocks, nodes, inputLength, decodedLength);
    }

    /// <summary>
    /// The header declares the unit's total size. Reading only the 48-byte header lets one root's
    /// concatenated chain be measured without decoding every block table; the worker still parses
    /// the tables when it opens its unit. A declared size outside the source falls back to the
    /// full table parse so corrupt input keeps reporting its real error.
    /// </summary>
    public bool TryGetUnitLength(IRandomAccessSource source, out long length)
    {
        length = 0;
        try
        {
            if (!EndfieldVfsLayout.HasSignature(source)) return false;
            var header = EndfieldVfsLayout.ReadHeader(source);
            // BlocksInfoAtTheEnd makes the table's own end part of the unit; read the table there
            // instead of trusting the declared size alone. For the common prefix-table layout the
            // declared size is dataOffset + Σ compressedSize, so the header alone suffices.
            if ((header.Flags & 0x80) == 0 && header.Size > 0 &&
                header.Size <= (ulong)source.Length && header.Size >= (ulong)header.DataOffset)
            {
                length = (long)header.Size;
                return length > 0;
            }

            var description = ReadDescription(source);
            length = description.InputLength;
            return length > 0 && length <= source.Length;
        }
        catch (Exception ex) when (ex is InvalidDataException or NotSupportedException or IOException or
                                       OverflowException or ArgumentException)
        {
            return false;
        }
    }

    public IAssetContainer Open(IRandomAccessSource source, ContainerReadContext context,
        CancellationToken cancellationToken = default)
    {
        var description = ReadDescription(source, cancellationToken);
        var header = description.Header;
        var blocks = description.Blocks;
        var nodes = description.Nodes;
        var inputLength = description.InputLength;
        var decodedLength = description.DecodedLength;
        context.Trace(new(Name + ".header", source.Name, 0, header.BlockInfoOffset,
            Detail: $"flags=0x{header.Flags:X}, encFlags=0x{header.EncFlags:X}, " +
                $"blocksInfo={header.CompressedBlocksInfoSize}/{header.UncompressedBlocksInfoSize}, dataOffset={header.DataOffset}"));
        var cipher = VfsAesTransform.CreateDefault();
        using var output = new RoutedCacheStream(context.Cache, "endfield-vfs",
            expectedLength: description.DecodedLength, cancellationToken: cancellationToken);
        var offset = header.DataOffset;
        var protectedBlocks = 0;
        List<(long Offset, long Size)>? protectedRanges = null;
        var decodedOffset = 0L;

        // A VFS stores its blocks back to back, and single-game blocks are frequently only a few
        // hundred bytes (a protected block may cover one 220-byte object). Reading exactly one
        // block per call turns a multi-hundred-MB .chk into hundreds of thousands of dependent
        // small reads; while several roots run in parallel the latency is hidden, but when a batch
        // tail leaves one or two large roots, read throughput collapses to a few MB/s. Pull a run
        // of consecutive blocks with one sequential read and flush decoded bytes in batches.
        // Grouping is an I/O strategy, never a data limit: an oversized block grows the buffer.
        const int IoGroupSize = 1 << 20;
        var inputBuffer = ArrayPool<byte>.Shared.Rent(IoGroupSize);
        var outputBuffer = ArrayPool<byte>.Shared.Rent(IoGroupSize);
        byte[]? decodedBuffer = null;
        var outputUsed = 0;
        try
        {
            void FlushOutput()
            {
                if (outputUsed == 0) return;
                output.Write(outputBuffer.AsSpan(0, outputUsed));
                outputUsed = 0;
            }

            void AppendOutput(ReadOnlySpan<byte> bytes)
            {
                if (bytes.Length >= outputBuffer.Length)
                {
                    FlushOutput();
                    output.Write(bytes);
                    return;
                }

                if (bytes.Length > outputBuffer.Length - outputUsed) FlushOutput();
                bytes.CopyTo(outputBuffer.AsSpan(outputUsed));
                outputUsed += bytes.Length;
            }

            var index = 0;
            while (index < blocks.Length)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var block = blocks[index];
                if (block.CompressedSize > source.Length - offset)
                    throw new InvalidDataException("Endfield VFS block range is outside the source.");

                // 0x80 blocks are protected/encrypted data that the native reader also cannot
                // expose to the asset layer. Their index entry carries one extra uint32 (already
                // consumed by the table parser); the payload must still be skipped so every later
                // block and node keeps its offset, and the declared output is zero-filled.
                if ((block.Flags & 0x80) != 0)
                {
                    protectedBlocks++;
                    (protectedRanges ??= []).Add((decodedOffset, block.UncompressedSize));
                    checked { decodedOffset += block.UncompressedSize; }
                    offset += block.CompressedSize;
                    // Ordered output: pending decoded bytes belong before this zero fill.
                    FlushOutput();
                    WriteZeros(output, block.UncompressedSize);
                    index++;
                    continue;
                }

                if (block.CompressedSize > Array.MaxLength || block.UncompressedSize > Array.MaxLength)
                    throw new SystemCapacityException(
                        $"Endfield VFS block {block.CompressedSize}/{block.UncompressedSize} bytes exceeds the CLR array limit {Array.MaxLength}.");

                var flags = (int)(block.Flags & 0x3F);
                if (flags is not 0 and not 5)
                    throw new NotSupportedException($"Endfield VFS block compression {flags} is not supported.");
                if (flags == 0 && block.CompressedSize != block.UncompressedSize)
                    throw new InvalidDataException("Uncompressed Endfield VFS block sizes differ.");

                // Extend the run while the following blocks stay decodable and share one read.
                long groupLength = block.CompressedSize;
                var end = index + 1;
                while (end < blocks.Length)
                {
                    var next = blocks[end];
                    if ((next.Flags & 0x80) != 0) break;
                    var nextFlags = (int)(next.Flags & 0x3F);
                    // Let the single-block path report unsupported compression unchanged.
                    if (nextFlags is not 0 and not 5) break;
                    // A block whose payload lies past the source is reported by the next iteration.
                    if (next.CompressedSize > source.Length - offset - groupLength) break;
                    if (groupLength + next.CompressedSize > inputBuffer.Length) break;
                    groupLength += next.CompressedSize;
                    end++;
                }

                if (groupLength > inputBuffer.Length)
                {
                    // Rent before releasing the old array: a failed allocation must not leave a
                    // returned buffer reachable for a second Return in the finally block.
                    var larger = ArrayPool<byte>.Shared.Rent((int)groupLength);
                    ArrayPool<byte>.Shared.Return(inputBuffer);
                    inputBuffer = larger;
                }

                source.ReadExactly(offset, inputBuffer.AsSpan(0, (int)groupLength));
                var groupUsed = 0;
                for (; index < end; index++)
                {
                    var item = blocks[index];
                    // Every block of the run repeats the same validation: the head check above only
                    // rejects early; grouped neighbors must not bypass format/capacity checks.
                    if (item.CompressedSize > Array.MaxLength || item.UncompressedSize > Array.MaxLength)
                        throw new SystemCapacityException(
                            $"Endfield VFS block {item.CompressedSize}/{item.UncompressedSize} bytes exceeds the CLR array limit {Array.MaxLength}.");

                    checked { decodedOffset += item.UncompressedSize; }
                    var payload = inputBuffer.AsSpan(groupUsed, (int)item.CompressedSize);
                    groupUsed += (int)item.CompressedSize;
                    var itemFlags = (int)(item.Flags & 0x3F);
                    if (itemFlags == 0)
                    {
                        if (item.CompressedSize != item.UncompressedSize)
                            throw new InvalidDataException("Uncompressed Endfield VFS block sizes differ.");
                        // Uncompressed blocks are their own decoded bytes: no copy into a payload.
                        AppendOutput(payload);
                        continue;
                    }

                    cipher.DecryptBlock(payload);
                    if (decodedBuffer is null || decodedBuffer.Length < item.UncompressedSize)
                    {
                        var larger = ArrayPool<byte>.Shared.Rent((int)item.UncompressedSize);
                        if (decodedBuffer is not null) ArrayPool<byte>.Shared.Return(decodedBuffer);
                        decodedBuffer = larger;
                    }

                    var decoded = decodedBuffer.AsSpan(0, (int)item.UncompressedSize);
                    var written = Lz4InvBlockDecoder.Decompress(payload, decoded);
                    if (written != decoded.Length)
                        throw new InvalidDataException($"Endfield VFS block wrote {written} bytes, expected {decoded.Length}.");
                    AppendOutput(decoded);
                }

                offset += groupLength;
            }

            FlushOutput();
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(inputBuffer);
            ArrayPool<byte>.Shared.Return(outputBuffer);
            if (decodedBuffer is not null) ArrayPool<byte>.Shared.Return(decodedBuffer);
        }

        if (protectedBlocks > 0)
            context.Diagnostics.Warning(
                $"Endfield VFS contains {protectedBlocks} protected (0x80) block(s) at decoded " +
                $"offset(s) {string.Join(", ", protectedRanges!.Select(static r => $"0x{r.Offset:X}+0x{r.Size:X}"))}; " +
                "their object data is encrypted and unavailable, so objects inside them are empty.",
                source.Name);

        if (output.Length != decodedLength)
            throw new InvalidDataException("Endfield VFS decoded size differs from its block table.");
        foreach (var node in nodes)
        {
            if (node.Offset > output.Length || node.Size > output.Length - node.Offset)
                throw new InvalidDataException($"Endfield VFS node '{node.Path}' range is outside the decoded blocks.");
        }

        var decodedSource = output.Complete();
        context.Trace(new(Name + ".blocks", source.Name, header.DataOffset, decodedLength,
            Detail: $"inputLength={inputLength}, blocks={blocks.Length}, protected={protectedBlocks}, nodes={nodes.Length}, lz4inv+aes"));
        return new EndfieldVfsContainer(inputLength, decodedSource, nodes);
    }

    private static void WriteZeros(Stream output, long count)
    {
        if (count <= 0) return;
        var zeros = new byte[(int)Math.Min(count, 1 << 16)];
        while (count > 0)
        {
            var chunk = (int)Math.Min(count, zeros.Length);
            output.Write(zeros, 0, chunk);
            count -= chunk;
        }
    }

    private sealed class EndfieldVfsContainer(long inputLength, IRandomAccessSource source,
        EndfieldVfsNode[] nodes) : IAssetContainer
    {
        public long InputLength => inputLength;
        public IReadOnlyList<BundleNode> Nodes { get; } = nodes
            .Select(static node => new BundleNode(node.Offset, node.Size, node.Flags, node.Path)).ToArray();
        public IRandomAccessSource OpenNode(int index) => source.Slice(nodes[index].Offset, nodes[index].Size, nodes[index].Path);
        public void Dispose() => source.Dispose();
    }
}




