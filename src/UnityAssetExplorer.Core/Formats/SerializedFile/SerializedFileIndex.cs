using UnityAssetExplorer.Core.Diagnostics;
using UnityAssetExplorer.Core.Formats.TypeTree;
using UnityAssetExplorer.Core.IO;
using UnityAssetExplorer.Core.IO.Buffers;

namespace UnityAssetExplorer.Core.Formats.SerializedFile;

public sealed record SerializedFileHeader(
    uint MetadataSize,
    long FileSize,
    uint Version,
    long DataOffset,
    byte Endianess,
    byte[] Reserved);

public sealed class SerializedType
{
    public int ClassId { get; init; }
    /// <summary>Original integer stored on disk, before a selected metadata codec.</summary>
    public int RawClassId { get; init; }
    public bool IsStripped { get; init; }
    public short ScriptTypeIndex { get; init; }
    public byte[]? ScriptId { get; init; }
    public byte[]? OldTypeHash { get; init; }
    public TypeTree.TypeTree? Type { get; init; }
    public int[] TypeDependencies { get; init; } = [];
    public string? ClassName { get; init; }
    public string? Namespace { get; init; }
    public string? AssemblyName { get; init; }
}

public sealed record SerializedObjectInfo(
    long PathId,
    long DataOffset,
    uint Size,
    int TypeId,
    int ClassId,
    bool IsDestroyed,
    bool Stripped,
    string? CustomTypeName = null)
{
    public string TypeName => CustomTypeName ?? ClassIdNames.GetName(ClassId);
}

public sealed record ExternalReference(Guid Guid, int Type, string PathName, string FileName);

public sealed class SerializedFileIndex : IDisposable
{
    private readonly IRandomAccessSource _source;
    private readonly SerializedFileReadOptions _readOptions;
    private bool _disposed;

    private SerializedFileIndex(
        IRandomAccessSource source,
        SerializedFileHeader header,
        string unityVersion,
        int targetPlatform,
        int rawTargetPlatform,
        bool enableTypeTree,
        IReadOnlyList<SerializedType> types,
        IReadOnlyList<SerializedObjectInfo> objects,
        IReadOnlyList<ExternalReference> externals,
        IReadOnlyList<SerializedType> refTypes,
        long metadataBytesConsumed,
        SerializedFileReadOptions readOptions)
    {
        _source = source;
        Header = header;
        UnityVersion = unityVersion;
        TargetPlatform = targetPlatform;
        RawTargetPlatform = rawTargetPlatform;
        EnableTypeTree = enableTypeTree;
        Types = types;
        Objects = objects;
        Externals = externals;
        RefTypes = refTypes;
        MetadataBytesConsumed = metadataBytesConsumed;
        _readOptions = readOptions;
    }

    public SerializedFileHeader Header { get; }

    public string UnityVersion { get; }

    public int TargetPlatform { get; }
    public int RawTargetPlatform { get; }

    public bool EnableTypeTree { get; }

    public IReadOnlyList<SerializedType> Types { get; }

    public IReadOnlyList<SerializedObjectInfo> Objects { get; }

    public IReadOnlyList<ExternalReference> Externals { get; }

    public IReadOnlyList<SerializedType> RefTypes { get; }

    public long MetadataBytesConsumed { get; }

    public IRandomAccessSource Source => _source;

    public IRandomAccessSource OpenObject(SerializedObjectInfo info)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return _source.Slice(info.DataOffset, info.Size, $"object:{info.PathId}");
    }

    public string ReadObjectName(SerializedObjectInfo info, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        cancellationToken.ThrowIfCancellationRequested();
        if (info.Size == 0 || (!ClassIdNames.HasLeadingName(info.ClassId) && !_readOptions.LeadingNamedTypes.Contains(info.ClassId)))
        {
            return string.Empty;
        }

        var cursor = new SourceCursor(_source, info.DataOffset, info.Size,
            Header.Endianess == 0 ? ByteOrder.LittleEndian : ByteOrder.BigEndian,
            bufferSize: (int)Math.Min(info.Size, 128), cancellationToken: cancellationToken);
        if (TargetPlatform == -2)
        {
            cursor.Skip(4); // m_ObjectHideFlags
            var pptrSize = 4 + (Header.Version < 14 ? 4 : 8);
            cursor.Skip(pptrSize * 2);
        }

        try
        {
            return cursor.ReadAlignedString();
        }
        catch (InvalidDataException)
        {
            return string.Empty;
        }
    }

    public static SerializedFileIndex Open(
        IRandomAccessSource source,
        DiagnosticBag diagnostics,
        CancellationToken cancellationToken = default)
        => Open(source, diagnostics, SerializedFileReadOptions.Default, cancellationToken);

    public static SerializedFileIndex Open(
        IRandomAccessSource source,
        DiagnosticBag diagnostics,
        SerializedFileReadOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(diagnostics);
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(options);

        var headerBytes = new byte[(int)Math.Min(source.Length, 64)];
        source.ReadExactly(0, headerBytes);
        var headerCursor = new ByteCursor(headerBytes, ByteOrder.BigEndian);

        var metadataSize = headerCursor.ReadUInt32();
        var fileSize = (long)headerCursor.ReadUInt32();
        var version = headerCursor.ReadUInt32();
        var dataOffset = (long)headerCursor.ReadUInt32();
        if (version is < 9 or > 23)
        {
            throw new NotSupportedException($"SerializedFile '{source.Name}' version {version} is not supported.");
        }

        byte endianess = 0;
        byte[] reserved = new byte[3];

        if (version >= 9)
        {
            endianess = headerCursor.ReadByte();
            reserved = headerCursor.ReadBytes(3).ToArray();
        }
        else
        {
            throw new NotSupportedException($"SerializedFile '{source.Name}' version {version} is not supported.");
        }

        if (version >= 22)
        {
            metadataSize = headerCursor.ReadUInt32();
            fileSize = headerCursor.ReadInt64();
            dataOffset = headerCursor.ReadInt64();
            headerCursor.ReadInt64(); // unknown
        }
        var header = new SerializedFileHeader(metadataSize, fileSize, version, dataOffset, endianess, reserved);

        if (fileSize != source.Length)
        {
            diagnostics.Warning(
                $"SerializedFile declares {fileSize} bytes, source is {source.Length}.",
                source.Name);
        }

        if (metadataSize == 0)
        {
            throw new InvalidDataException($"SerializedFile '{source.Name}' metadata size {metadataSize} is invalid.");
        }

        var headerSize = version >= 22 ? 48 : 20;
        if (endianess > 1)
        {
            throw new InvalidDataException($"SerializedFile '{source.Name}' endianess {endianess} is invalid.");
        }

        if ((long)headerSize + metadataSize > source.Length ||
            (long)headerSize + metadataSize > dataOffset || dataOffset > source.Length)
        {
            throw new InvalidDataException($"SerializedFile '{source.Name}' metadata range is outside the source.");
        }

        var order = endianess == 0 ? ByteOrder.LittleEndian : ByteOrder.BigEndian;
        var cursor = new SourceCursor(source, headerSize, metadataSize, order,
            bufferSize: (int)Math.Min(metadataSize, 32 << 10), cancellationToken: cancellationToken);

        var unityVersion = version >= 7 ? cursor.ReadStringToNull() : "2.5.0f5";
        var targetPlatform = version >= 8 ? cursor.ReadInt32() : 0;
        var rawTargetPlatform = targetPlatform;
        unityVersion = options.UnityVersionOverride ?? unityVersion;
        targetPlatform = options.TargetPlatformOverride ?? (targetPlatform == -2 ? options.NoTargetPlatformOverride ?? targetPlatform : targetPlatform);
        var enableTypeTree = version >= 13 ? cursor.ReadBoolean() : true;

        var minimumTypeBytes = MinimumTypeBytes(version, enableTypeTree, isRefType: false);
        var afterObjectsBytes = (version >= 11 ? 4 : 0) + 4 + (version >= 20 ? 4 : 0) + 1;
        var afterTypesBytes = (version < 14 ? 4 : 0) + 4 + afterObjectsBytes;
        var typeCount = cursor.ReadCount(minimumTypeBytes, afterTypesBytes);

        var types = new SerializedType[ArrayCapacity.Length(typeCount)];
        for (var i = 0; i < typeCount; i++)
        {
            types[i] = ReadType(cursor, header, enableTypeTree, false, options, cancellationToken);
        }

        var bigIdEnabled = version is >= 7 and < 14 ? cursor.ReadInt32() : 0;

        var minimumObjectBytes = (bigIdEnabled != 0 || version >= 14 ? 8 : 4) +
                                 (version >= 22 ? 8 : 4) + 8 + (version < 16 ? 2 : 0) +
                                 (version < 11 ? 2 : 0) + (version is >= 11 and < 17 ? 2 : 0) +
                                 (version is 15 or 16 ? 1 : 0);
        var objectCount = cursor.ReadCount(minimumObjectBytes, afterObjectsBytes);
        if (version >= 14 && objectCount > 0)
        {
            // Alignment is before each entry; only the last entry may omit its following padding.
            var firstPadding = (4 - cursor.Position % 4) % 4;
            var objectStride = (minimumObjectBytes + 3) & ~3;
            cursor.ValidateCount(objectCount - 1, objectStride,
                afterObjectsBytes + firstPadding + minimumObjectBytes);
        }

        var objects = new SerializedObjectInfo[ArrayCapacity.Length(objectCount)];
        for (var i = 0; i < objectCount; i++)
        {
            long pathId;
            if (bigIdEnabled != 0)
            {
                pathId = cursor.ReadInt64();
            }
            else if (version < 14)
            {
                pathId = cursor.ReadInt32();
            }
            else
            {
                cursor.Align(4);
                pathId = cursor.ReadInt64();
            }

            var byteStart = version >= 22 ? cursor.ReadInt64() : cursor.ReadUInt32();
            var byteSize = cursor.ReadUInt32();
            var typeId = cursor.ReadInt32();
            int classId;
            if (version < 16)
            {
                var encodedClassId = cursor.ReadUInt16();
                classId = options.ClassIdDecoder?.Decode(encodedClassId, header) ?? encodedClassId;
            }
            else
            {
                if ((uint)typeId >= (uint)types.Length)
                {
                    throw new InvalidDataException($"Object {pathId} in '{source.Name}' references type index {typeId}.");
                }

                classId = types[typeId].ClassId;
            }

            var destroyed = version < 11 && cursor.ReadUInt16() != 0;
            if (version is >= 11 and < 17)
            {
                cursor.ReadInt16(); // scriptTypeIndex
            }

            var stripped = version is 15 or 16 && cursor.ReadByte() != 0;

            var objectOffset = checked(dataOffset + byteStart);
            if (byteStart < 0 || objectOffset > source.Length || byteSize > source.Length - objectOffset)
            {
                throw new InvalidDataException($"Object {pathId} range is outside '{source.Name}'.");
            }

            objects[i] = new SerializedObjectInfo(
                pathId,
                objectOffset,
                byteSize,
                typeId,
                classId,
                destroyed,
                stripped,
                options.TypeNames.GetValueOrDefault(classId));
        }

        if (version >= 11)
        {
            var afterScriptsBytes = 4 + (version >= 20 ? 4 : 0) + 1;
            var scriptStride = version < 14 ? 8 : 12;
            var scriptCount = cursor.ReadCount(scriptStride, afterScriptsBytes);
            if (version >= 14 && scriptCount > 0)
            {
                var firstPadding = (4 - cursor.Position % 4) % 4;
                cursor.ValidateCount(scriptCount, scriptStride, afterScriptsBytes + firstPadding);
            }

            for (var i = 0; i < scriptCount; i++)
            {
                cursor.ReadInt32();
                if (version < 14)
                {
                    cursor.ReadInt32();
                }
                else
                {
                    cursor.Align(4);
                    cursor.ReadInt64();
                }
            }
        }

        var externalCount = cursor.ReadCount(22, (version >= 20 ? 4 : 0) + 1);

        var externals = new ExternalReference[ArrayCapacity.Length(externalCount)];
        for (var i = 0; i < externalCount; i++)
        {
            if (version >= 6)
            {
                cursor.ReadStringToNull();
            }

            Guid guid = default;
            var type = 0;
            if (version >= 5)
            {
                guid = new Guid(cursor.ReadBytes(16));
                type = cursor.ReadInt32();
            }

            var pathName = cursor.ReadStringToNull();
            externals[i] = new ExternalReference(guid, type, pathName, Path.GetFileName(pathName));
        }

        var refTypes = Array.Empty<SerializedType>();
        if (version >= 20)
        {
            var refTypeCount = cursor.ReadCount(MinimumTypeBytes(version, enableTypeTree, isRefType: true), 1);

            refTypes = new SerializedType[ArrayCapacity.Length(refTypeCount)];
            for (var i = 0; i < refTypeCount; i++)
            {
                refTypes[i] = ReadType(cursor, header, enableTypeTree, true, options, cancellationToken);
            }
        }

        if (version >= 5)
        {
            cursor.ReadStringToNull(); // userInformation
        }

        if (version == 23 && cursor.Remaining != 0)
        {
            throw new InvalidDataException($"SerializedFile '{source.Name}' v23 has {cursor.Remaining} unconsumed metadata bytes at 0x{cursor.Position:X}.");
        }

        return new SerializedFileIndex(
            source,
            header,
            unityVersion,
            targetPlatform,
            rawTargetPlatform,
            enableTypeTree,
            types,
            objects,
            externals,
            refTypes,
            cursor.Position,
            options);
    }

    private static int MinimumTypeBytes(uint version, bool enableTypeTree, bool isRefType)
    {
        var bytes = 4 + (version >= 16 ? 1 : 0) + (version >= 17 ? 2 : 0) + (version >= 13 ? 16 : 0);
        if (enableTypeTree)
        {
            bytes += 8; // node count and string-buffer byte count
            if (version == 23) bytes += 28; // hash, blob byte count, 'mhtt', blob version
            if (version >= 21) bytes += isRefType ? 3 : 4; // three C strings, or dependency count
        }
        return bytes;
    }

    private static SerializedType ReadType(
        SourceCursor cursor,
        SerializedFileHeader header,
        bool enableTypeTree,
        bool isRefType,
        SerializedFileReadOptions options,
        CancellationToken cancellationToken)
    {
        var version = header.Version;
        var encodedClassId = cursor.ReadInt32();
        var classId = options.ClassIdDecoder?.Decode(encodedClassId, header) ?? encodedClassId;
        var isStripped = version >= 16 && cursor.ReadBoolean();
        var scriptTypeIndex = version >= 17 ? cursor.ReadInt16() : (short)0;

        byte[]? scriptId = null;
        byte[]? oldTypeHash = null;
        if (version >= 13)
        {
            if ((isRefType && scriptTypeIndex >= 0) ||
                (version < 16 && classId < 0) ||
                (version >= 16 && classId == 114))
            {
                scriptId = cursor.ReadBytes(16).ToArray();
            }

            oldTypeHash = cursor.ReadBytes(16).ToArray();
        }

        TypeTree.TypeTree? type = null;
        int[] dependencies = [];
        string? className = null;
        string? typeNamespace = null;
        string? assemblyName = null;
        if (enableTypeTree)
        {
            if (version >= 12 || version == 10)
            {
                type = TypeTree.TypeTree.Read(cursor, version, cancellationToken);
                if (options.TypeTreeCache is { } typeCache) type = typeCache.Intern(type);
            }
            else
            {
                throw new NotSupportedException($"Legacy TypeTree encoding (version {version}) is not supported.");
            }

            if (version >= 21)
            {
                if (isRefType)
                {
                    className = cursor.ReadStringToNull();
                    typeNamespace = cursor.ReadStringToNull();
                    assemblyName = cursor.ReadStringToNull();
                }
                else
                {
                    var count = cursor.ReadCount(4);
                    dependencies = new int[ArrayCapacity.Length(count)];
                    for (var i = 0; i < count; i++)
                    {
                        dependencies[i] = cursor.ReadInt32();
                    }
                }
            }
        }

        return new SerializedType
        {
            ClassId = classId,
            RawClassId = encodedClassId,
            IsStripped = isStripped,
            ScriptTypeIndex = scriptTypeIndex,
            ScriptId = scriptId,
            OldTypeHash = oldTypeHash,
            Type = type,
            TypeDependencies = dependencies,
            ClassName = className,
            Namespace = typeNamespace,
            AssemblyName = assemblyName,
        };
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
