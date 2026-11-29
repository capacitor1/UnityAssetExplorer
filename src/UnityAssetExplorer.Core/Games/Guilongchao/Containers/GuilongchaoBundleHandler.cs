using System.Buffers;
using UnityAssetExplorer.Core.Diagnostics;
using UnityAssetExplorer.Core.Formats.Container;
using UnityAssetExplorer.Core.Formats.Container.Bundle;
using UnityAssetExplorer.Core.Games.Guilongchao.Crypto;
using UnityAssetExplorer.Core.IO;
using UnityAssetExplorer.Core.IO.Buffers;
using UnityAssetExplorer.Core.IO.Cache;

namespace UnityAssetExplorer.Core.Games.Guilongchao.Containers;

/// <summary>
/// GuiLongChao <c>.dab</c> containers: a file is a concatenation of independent UnityFS units.
/// Each unit has a standard header, a private 12-byte record, zero-initialized LZ4 blocks-info and
/// data blocks that continue the unit's 64 KiB LZ4 window. Blocks with the 0x100 flag rotate their
/// leading LZ4 control bytes through <see cref="GuilongchaoBlockCipher"/>.
/// </summary>
public sealed class GuilongchaoBundleHandler : IConcatenatedContainerHandler
{
    private const int HistoryWindow = 65536;

    public string Name => "enc.guilongchao.unityfs";

    public bool CanOpen(IRandomAccessSource source)
        => GuilongchaoBundleLayoutReader.TryGetUnitLength(source, out var length) &&
           length > 0 && length <= source.Length;

    public bool TryGetUnitLength(IRandomAccessSource source, out long length)
        => GuilongchaoBundleLayoutReader.TryGetUnitLength(source, out length);

    public IAssetContainer Open(IRandomAccessSource source, ContainerReadContext context,
        CancellationToken cancellationToken = default)
    {
        var layout = GuilongchaoBundleLayoutReader.Read(source, cancellationToken);
        context.Trace(new(Name + ".header", source.Name, layout.Size, layout.DataLength,
            Detail: $"version={layout.Version}, flags=0x{layout.Flags:X}, blocks={layout.Blocks.Length}, " +
                $"nodes={layout.Nodes.Length}, record={layout.Cipher is not null}"));

        using var output = new RoutedCacheStream(context.Cache, "guilongchao-bundle",
            expectedLength: layout.DataLength, cancellationToken: cancellationToken);
        var (compressedBuffer, decodedBuffer) = AllocateBlockBuffers(layout.Blocks);
        var history = new byte[HistoryWindow];
        long position = layout.DataOffset;
        for (var index = 0; index < layout.Blocks.Length; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var block = layout.Blocks[index];
            using var input = source.Slice(position, block.CompressedSize, source.Name + "[block]");
            position = checked(position + block.CompressedSize);
            DecodeBlock(block, index, input, output, layout.Cipher, compressedBuffer, decodedBuffer,
                history, cancellationToken);
        }

        if (output.Length != layout.DataLength)
        {
            throw new InvalidDataException(
                $"Bundle decoded {output.Length} bytes, expected {layout.DataLength}.");
        }

        var decoded = output.Complete();
        context.Trace(new(Name + ".blocks", source.Name, layout.Size, layout.DataLength,
            Detail: "GuiLongChao record + linked LZ4 blocks -> session RAM/VFS cache"));
        return new GuilongchaoBundleContainer(layout, decoded);
    }

    /// <summary>
    /// Buffers are sized from the largest block in this unit and reused across the whole unit. The
    /// CLR array limit is the only refusal; the streaming path cannot carry an LZ4 history window.
    /// </summary>
    private static (byte[]? Compressed, byte[]? Decoded) AllocateBlockBuffers(
        ReadOnlySpan<GuilongchaoBundleBlock> blocks)
    {
        long maxCompressed = 0;
        long maxDecoded = 0;
        foreach (var block in blocks)
        {
            if (block.Compression == BundleCompression.None) continue;
            maxCompressed = Math.Max(maxCompressed, block.CompressedSize);
            maxDecoded = Math.Max(maxDecoded, block.UncompressedSize);
        }

        var compressed = maxCompressed > 0 && maxCompressed <= Array.MaxLength
            ? new byte[(int)maxCompressed]
            : null;
        var decoded = maxDecoded > 0 && maxDecoded <= Array.MaxLength
            ? new byte[(int)maxDecoded]
            : null;
        return (compressed, decoded);
    }

    private static void DecodeBlock(GuilongchaoBundleBlock block, int index, IRandomAccessSource input,
        Stream output, GuilongchaoBlockCipher? cipher, byte[]? compressedBuffer, byte[]? decodedBuffer,
        byte[] history, CancellationToken cancellationToken)
    {
        var compression = block.Compression;
        if (compression == BundleCompression.None)
        {
            if (block.CompressedSize != block.UncompressedSize)
            {
                throw new InvalidDataException("GuiLongChao uncompressed block sizes differ.");
            }

            CopyUncompressed(input, output, history, cancellationToken);
            return;
        }

        if (compression is not (BundleCompression.Lz4 or BundleCompression.Lz4Hc))
        {
            throw new NotSupportedException(
                $"GuiLongChao block compression {compression} is not supported.");
        }

        if (block.CompressedSize > Array.MaxLength || block.UncompressedSize > Array.MaxLength)
        {
            throw new SystemCapacityException(
                $"Bundle block {index} is {block.CompressedSize}/{block.UncompressedSize} bytes; " +
                $"the CLR array limit is {Array.MaxLength}.");
        }

        var compressedLength = (int)block.CompressedSize;
        var decodedLength = (int)block.UncompressedSize;
        var compressed = compressedBuffer is not null && compressedBuffer.Length >= compressedLength
            ? compressedBuffer
            : new byte[compressedLength];
        var decoded = decodedBuffer is not null && decodedBuffer.Length >= decodedLength
            ? decodedBuffer
            : new byte[decodedLength];
        var compressedSpan = compressed.AsSpan(0, compressedLength);
        var decodedSpan = decoded.AsSpan(0, decodedLength);
        input.ReadExactly(0, compressedSpan);

        if ((block.Flags & GuilongchaoBlockCipher.EncryptedBlockBit) != 0)
        {
            if (cipher is null)
            {
                throw new InvalidDataException(
                    "Block is GuiLongChao-encrypted but the unit carried no header record.");
            }

            cipher.DecryptBlock(compressedSpan, index);
        }

        // Data blocks continue the unit's LZ4 window, so the previous decoded bytes are the
        // dictionary. The unit-owned 64 KiB buffer is passed directly; K4os only reads history.
        var written = Lz4BlockDecoder.Decompress(compressedSpan, decodedSpan, history);
        if (written != decodedLength)
        {
            throw new InvalidDataException(
                $"GuiLongChao LZ4 block wrote {written} bytes, expected {decodedLength}.");
        }

        output.Write(decodedSpan);
        UpdateHistory(history, decodedSpan);
    }

    private static void CopyUncompressed(IRandomAccessSource input, Stream output, byte[] history,
        CancellationToken cancellationToken)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(HistoryWindow);
        try
        {
            var offset = 0L;
            while (offset < input.Length)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var count = (int)Math.Min(buffer.Length, input.Length - offset);
                var span = buffer.AsSpan(0, count);
                input.ReadExactly(offset, span);
                output.Write(span);
                UpdateHistory(history, span);
                offset += count;
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static void UpdateHistory(byte[] history, ReadOnlySpan<byte> data)
    {
        if (data.Length >= history.Length)
        {
            data[^history.Length..].CopyTo(history);
            return;
        }

        var keep = history.Length - data.Length;
        history.AsSpan(data.Length, keep).CopyTo(history);
        data.CopyTo(history.AsSpan(keep));
    }

    private sealed class GuilongchaoBundleContainer(GuilongchaoBundleLayout layout,
        IRandomAccessSource source) : IAssetContainer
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
