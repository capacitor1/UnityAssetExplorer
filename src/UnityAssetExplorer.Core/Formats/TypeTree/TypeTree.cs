using System.Text;
using UnityAssetExplorer.Core.IO.Buffers;

namespace UnityAssetExplorer.Core.Formats.TypeTree;

public sealed class TypeTreeNode
{
    public ushort Version { get; init; }
    /// <summary>On-disk levels are bytes; synthesized layouts use the full CLR integer range.</summary>
    public int Level { get; init; }
    public byte TypeFlags { get; init; }
    public uint TypeStrOffset { get; init; }
    public uint NameStrOffset { get; init; }
    public int ByteSize { get; init; }
    public int Index { get; init; }
    public int MetaFlag { get; init; }
    public ulong RefTypeHash { get; init; }
    public string Type { get; internal set; } = string.Empty;
    public string Name { get; internal set; } = string.Empty;
}

public sealed class TypeTree
{
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    public required IReadOnlyList<TypeTreeNode> Nodes { get; init; }
    public required byte[] StringBuffer { get; init; }

    /// <summary>The v23 blob's opaque 16-byte identifier, not a verified checksum.</summary>
    public byte[]? BlobHash { get; init; }
    public uint? BlobVersion { get; init; }
    public uint? BlobSize { get; init; }

    public static TypeTree Read(SourceCursor cursor, uint serializedFileVersion,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(cursor);
        cancellationToken.ThrowIfCancellationRequested();
        if (serializedFileVersion > 23)
        {
            throw new NotSupportedException($"TypeTree encoding for SerializedFile version {serializedFileVersion} is not supported.");
        }

        if (serializedFileVersion != 23)
        {
            return ReadNodes(cursor, serializedFileVersion, cancellationToken);
        }

        // v23 stores hash + byte length + an independently bounded 'mhtt'/version blob.
        // Counts must be checked inside that blob, not against adjacent SerializedType metadata.
        var envelopeOffset = cursor.Position;
        cursor.ValidateCount(1, 20);
        var hash = cursor.ReadBytes(16);
        var blobSize = cursor.ReadUInt32();
        if (blobSize < 16)
        {
            throw new InvalidDataException($"TypeTree envelope at cursor offset 0x{envelopeOffset:X} declares less than the 16-byte blob header ({blobSize} bytes).");
        }

        var blobOffset = cursor.Position;
        using var blob = cursor.ReadSlice(blobSize, "TypeTree blob");
        var blobCursor = new SourceCursor(blob, 0, blobSize, cursor.Order,
            bufferSize: (int)Math.Min(blobSize, 32 << 10), cancellationToken: cancellationToken);
        Span<byte> signature = stackalloc byte[4];
        blobCursor.ReadExactly(signature);
        if (!signature.SequenceEqual("mhtt"u8))
        {
            throw new InvalidDataException($"TypeTree blob at cursor offset 0x{blobOffset:X} has an invalid 'mhtt' signature.");
        }

        var blobVersion = blobCursor.ReadUInt32();
        if (blobVersion != serializedFileVersion)
        {
            throw new NotSupportedException(
                $"TypeTree blob version {blobVersion} at cursor offset 0x{blobOffset:X} is not supported for SerializedFile version {serializedFileVersion}.");
        }

        try
        {
            return ReadNodes(blobCursor, blobVersion, cancellationToken, hash, blobSize);
        }
        catch (InvalidDataException ex)
        {
            throw new InvalidDataException($"TypeTree blob at cursor offset 0x{blobOffset:X} failed: {ex.Message}", ex);
        }
    }

    private static TypeTree ReadNodes(SourceCursor cursor, uint serializedFileVersion,
        CancellationToken cancellationToken, byte[]? blobHash = null, uint? blobSize = null)
    {
        var nodeCount = cursor.ReadInt32();
        var stringBufferSize = cursor.ReadInt32();
        if (stringBufferSize < 0)
        {
            throw new InvalidDataException($"TypeTree string buffer size {stringBufferSize} is invalid.");
        }

        var nodeStride = serializedFileVersion >= 19 ? 32 : 24;
        cursor.ValidateCount(nodeCount, nodeStride, stringBufferSize);
        if (blobSize is not null && (long)nodeCount * nodeStride + stringBufferSize != cursor.Remaining)
        {
            throw new InvalidDataException(
                $"TypeTree node/string ranges do not fill the declared blob ({nodeCount} nodes, {stringBufferSize} string bytes, {cursor.Remaining} remaining bytes).");
        }

        var nodes = new TypeTreeNode[ArrayCapacity.Length(nodeCount)];
        for (var i = 0; i < nodeCount; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var node = new TypeTreeNode
            {
                Version = cursor.ReadUInt16(),
                Level = cursor.ReadByte(),
                TypeFlags = cursor.ReadByte(),
                TypeStrOffset = cursor.ReadUInt32(),
                NameStrOffset = cursor.ReadUInt32(),
                ByteSize = cursor.ReadInt32(),
                Index = cursor.ReadInt32(),
                MetaFlag = cursor.ReadInt32(),
                RefTypeHash = serializedFileVersion >= 19 ? cursor.ReadUInt64() : 0,
            };
            if ((i == 0 && node.Level != 0) ||
                (i > 0 && (node.Level == 0 || node.Level > nodes[i - 1].Level + 1)))
            {
                throw new InvalidDataException($"TypeTree node {i} has invalid level {node.Level}.");
            }

            nodes[i] = node;
        }

        var stringBuffer = cursor.ReadBytes(stringBufferSize);
        foreach (var node in nodes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            node.Type = ReadString(stringBuffer, node.TypeStrOffset);
            node.Name = ReadString(stringBuffer, node.NameStrOffset);
        }

        return new TypeTree
        {
            Nodes = nodes,
            StringBuffer = stringBuffer,
            BlobHash = blobHash,
            BlobVersion = blobSize is null ? null : serializedFileVersion,
            BlobSize = blobSize,
        };
    }

    private static string ReadString(byte[] buffer, uint offset)
    {
        if ((offset & 0x8000_0000) == 0)
        {
            var index = (int)offset;
            if ((uint)index >= (uint)buffer.Length)
            {
                throw new InvalidDataException($"TypeTree string offset 0x{offset:X} is outside its {buffer.Length}-byte string buffer.");
            }

            var end = Array.IndexOf(buffer, (byte)0, index);
            if (end < 0)
            {
                throw new InvalidDataException($"TypeTree string at 0x{offset:X} is not NUL-terminated within its string buffer.");
            }

            try
            {
                return StrictUtf8.GetString(buffer, index, end - index);
            }
            catch (DecoderFallbackException ex)
            {
                throw new InvalidDataException($"TypeTree string at 0x{offset:X} contains invalid UTF-8.", ex);
            }
        }

        var commonIndex = offset & 0x7FFF_FFFF;
        return CommonTypeStrings.TryGet(commonIndex, out var value)
            ? value
            : commonIndex.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }
}
