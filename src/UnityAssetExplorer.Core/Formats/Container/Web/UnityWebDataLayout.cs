using System.Text;
using UnityAssetExplorer.Core.IO;
using UnityAssetExplorer.Core.IO.Buffers;

namespace UnityAssetExplorer.Core.Formats.Container.Web;

/// <summary>One file entry in a <c>UnityWebData1.0</c> block; offsets are relative to the block.</summary>
internal readonly record struct UnityWebDataEntry(long Offset, long Size, string Path);

/// <summary>
/// Header of one <c>UnityWebData1.0</c> block:
/// <code>
/// u8[16]  "UnityWebData1.0\0"
/// u32     headerSize  (absolute offset of the first file inside the block)
/// repeat until headerSize:
///     u32 offset, u32 size, u32 pathLength, u8[pathLength] path (UTF-8)
/// </code>
/// File data starts at <c>headerSize</c>; <see cref="Length"/> is the block's consumed input size.
/// </summary>
internal sealed class UnityWebDataLayout
{
    private static ReadOnlySpan<byte> Signature => "UnityWebData1.0\0"u8;
    private const int PrefixSize = 20;

    private UnityWebDataLayout(UnityWebDataEntry[] entries, long headerEnd, long length)
    {
        Entries = entries;
        HeaderEnd = headerEnd;
        Length = length;
    }

    public UnityWebDataEntry[] Entries { get; }

    /// <summary>Offset where file data starts (the header's declared end).</summary>
    public long HeaderEnd { get; }

    /// <summary>Bytes consumed by this block: header plus the furthest file extent.</summary>
    public long Length { get; }

    public static UnityWebDataLayout Read(IRandomAccessSource source, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (source.Length < PrefixSize)
        {
            throw new InvalidDataException(
                $"UnityWebData block '{source.Name}' is {source.Length} bytes; its header needs at least {PrefixSize}.");
        }

        var cursor = new SourceCursor(source, 0, source.Length, ByteOrder.LittleEndian,
            bufferSize: (int)Math.Min(source.Length, 32 << 10), cancellationToken: cancellationToken);
        Span<byte> signature = stackalloc byte[16];
        cursor.ReadExactly(signature);
        if (!signature.SequenceEqual(Signature))
        {
            throw new InvalidDataException($"'{source.Name}' is not a UnityWebData1.0 block.");
        }

        var headerSize = cursor.ReadUInt32();
        if (headerSize < PrefixSize || headerSize > source.Length)
        {
            throw new InvalidDataException(
                $"UnityWebData header size {headerSize} is outside the {source.Length}-byte block '{source.Name}'.");
        }

        var entries = new List<UnityWebDataEntry>();
        long length = headerSize;
        while (cursor.Position < headerSize)
        {
            if (headerSize - cursor.Position < 12)
            {
                throw new InvalidDataException(
                    $"UnityWebData entry at 0x{cursor.Position:X} crosses the 0x{headerSize:X} header end.");
            }

            var offset = cursor.ReadUInt32();
            var size = cursor.ReadUInt32();
            var pathLength = cursor.ReadUInt32();
            if (pathLength == 0 || pathLength > int.MaxValue || pathLength > headerSize - cursor.Position)
            {
                throw new InvalidDataException(
                    $"UnityWebData entry at 0x{cursor.Position - 12:X} has an invalid path length {pathLength}.");
            }

            var path = Encoding.UTF8.GetString(cursor.ReadBytes((int)pathLength));
            var end = (long)offset + size;
            if (end > source.Length)
            {
                throw new InvalidDataException(
                    $"UnityWebData entry '{path}' range 0x{offset:X}+0x{size:X} exceeds the {source.Length}-byte block.");
            }

            entries.Add(new UnityWebDataEntry(offset, size, path));
            if (end > length)
            {
                length = end;
            }
        }

        return new UnityWebDataLayout([.. entries], headerSize, length);
    }
}
