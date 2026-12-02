// Standard Mesh field/version semantics: AnimeStudio/AssetStudio (MIT). See THIRD-PARTY-NOTICES.md.
using UnityAssetExplorer.Core.Assets.Common;
using System.Numerics;
using UnityAssetExplorer.Core.Formats.SerializedFile;
using UnityAssetExplorer.Core.IO;
using UnityAssetExplorer.Core.IO.Buffers;
using UnityAssetExplorer.Core.Plugins;
using UnityAssetExplorer.Core.Session;

namespace UnityAssetExplorer.Core.Assets.Mesh;

/// <summary>Independent serialized fields, not a synthetic uplift of the whole Mesh version.</summary>
public static class MeshLayoutHints
{
    public const string HasPackSkinDataToUv2Uv3 = "mesh.hasPackSkinDataToUV2UV3";
    public const string HasLegacySkin = "mesh.hasLegacySkin";
    public const string HasBlendWeightChannels = "mesh.hasBlendWeightChannels";
    public const string HasMetrics = "mesh.hasMetrics";
    public const string HasMetricsDirty = "mesh.hasMetricsDirty";
    public const string HasCloseDynamicCompression = "mesh.hasCloseDynamicCompression";
    public const string HasStreamingMeshFlag = "mesh.hasStreamingMeshFlag";
    public const string HasCollisionMeshFields = "mesh.hasCollisionMeshFields";
    public const string HasMeshMetrics2 = "mesh.hasMeshMetrics2";
    public const string HasBonesPerVertex = "mesh.hasBonesPerVertex";
    public const string HasPackedNormals101010 = "mesh.hasPackedNormals101010";
    /// <summary>Three Int32 compression-level fields follow the metrics-dirty/close-compression flags.</summary>
    public const string HasCompressLevelFields = "mesh.hasCompressLevelFields";
    /// <summary>A packed-skin boolean and alignment follow the compression-level fields.</summary>
    public const string HasLatePackSkinData = "mesh.hasLatePackSkinData";
    /// <summary>BVH bake flags, level bytes, baked size and data buffer follow the late pack-skin field.</summary>
    public const string HasBvhFields = "mesh.hasBvhFields";
    /// <summary>Declared opaque bytes at the end of the mesh object; values are never inferred.</summary>
    public const string OpaqueTrailerSize = "mesh.opaqueTrailerSize";
    /// <summary>Preserve every unparsed trailing byte as an opaque trailer; requires an explicit plugin layout.</summary>
    public const string PreserveOpaqueTail = "mesh.preserveOpaqueTail";
    /// <summary>Three BH3 high-precision position/tangent/UV booleans follow <c>m_IsReadable</c>.</summary>
    public const string HasBh3HighPrecisionFields = "mesh.hasBh3HighPrecisionFields";
    /// <summary>An m_VertexColorSkinning boolean follows keepVertices/keepIndices (BH3 type hash).</summary>
    public const string HasBh3VertexColorSkinning = "mesh.hasBh3VertexColorSkinning";
    /// <summary>A BH3 mesh-optimized boolean follows the two metrics floats.</summary>
    public const string HasBh3MeshOptimizedFlag = "mesh.hasBh3MeshOptimizedFlag";
    /// <summary>A full-precision-vertex-position boolean follows the collision-mesh flags.</summary>
    public const string HasFullPrecisionVertexPosition = "mesh.hasFullPrecisionVertexPosition";
    /// <summary>A use-for-soft-body boolean and alignment follow the pack-skin middle field.</summary>
    public const string HasUseForSoftBody = "mesh.hasUseForSoftBody";
    /// <summary>An <c>m_IsStreamingMesh</c> boolean follows StreamingInfo (GI places it before).</summary>
    public const string HasStreamingMeshFlagAfterStreamData = "mesh.hasStreamingMeshFlagAfterStreamData";
}

/// <summary>Submesh descriptor; FirstByte is a byte offset, not an index number.</summary>
public sealed record MeshSubMesh(int FirstByte, int IndexCount, int Topology,
    int BaseVertex, int FirstVertex, int VertexCount);

/// <summary>
/// Standard Unity 2.6–6000 mesh geometry. Inline/external vertex streams stay lazy while needed
/// channels are decoded; standalone OBJ does not allocate model-only skin/bind-pose/morph data.
/// Compressed channels override their uncompressed counterparts independently.
/// </summary>
public sealed partial class MeshView
{
    private MeshView(string name, int vertexCount, float[] vertices, float[]? normals, float[]? uv0,
        int uv0Dimension, uint[] indices, bool use16BitIndices, IReadOnlyList<MeshSubMesh> subMeshes,
        bool usesExternalStream, string unityVersion)
    {
        Name = name;
        VertexCount = vertexCount;
        Vertices = vertices;
        Normals = normals;
        Uv0 = uv0;
        Uv0Dimension = uv0 is null ? 0 : uv0Dimension;
        Indices = indices;
        Use16BitIndices = use16BitIndices;
        SubMeshes = subMeshes;
        UsesExternalStream = usesExternalStream;
        UnityVersion = unityVersion;
    }

    public string Name { get; }
    public int VertexCount { get; }
    /// <summary>XYZ triples.</summary>
    public float[] Vertices { get; }
    /// <summary>XYZ triples, or null when absent.</summary>
    public float[]? Normals { get; }
    public int Uv0Dimension { get; }
    public float[]? Uv0 { get; }
    public uint[] Indices { get; }
    public bool Use16BitIndices { get; }
    public IReadOnlyList<MeshSubMesh> SubMeshes { get; }
    public bool UsesExternalStream { get; }
    public string UnityVersion { get; }
    public byte Compression { get; private init; }
    public bool UsesCompressedGeometry { get; private init; }
    /// <summary>Model-only data; standalone OBJ does not allocate these arrays.</summary>
    public float[] BindPoses { get; private init; } = [];
    public MeshSkinData? Skin { get; private init; }
    public MeshBlendShapeData? BlendShapes { get; private init; }
    public bool HasVariableBoneWeights { get; private init; }
    public bool? PackSkinDataToUv2Uv3 { get; private init; }
    public uint? CurrentChannels { get; private init; }
    public Vector2? Metrics { get; private init; }
    public bool? MetricsDirty { get; private init; }
    public bool? CloseDynamicCompression { get; private init; }
    public bool? IsStreamingMesh { get; private init; }
    public long SerializedBytesConsumed { get; private init; }
    /// <summary>Borrowed, uninterpreted trailing bytes declared by an explicit plugin layout.</summary>
    public IRandomAccessSource? OpaqueTrailer { get; private init; }
    /// <summary>Plugin-owned private fields; Core consumers never inspect this bag.</summary>
    public AssetExtensionBag Extensions { get; } = new();
    private int _subMeshesValidated;

    public static MeshView Read(AssetEntry entry, CancellationToken cancellationToken = default)
        => AssetReadDispatcher.Read(entry, () => ReadStandard(entry, cancellationToken), cancellationToken);

    /// <summary>Standard layout only; plugins call this directly.</summary>
    public static MeshView ReadStandard(AssetEntry entry, CancellationToken cancellationToken = default)
        => ReadEntry(entry, false, cancellationToken);

    internal static MeshView ReadForModel(AssetEntry entry, CancellationToken cancellationToken = default)
        => AssetReadDispatcher.Read(entry, () => ReadStandardForModel(entry, cancellationToken),
            cancellationToken, includeModelData: true);

    internal static MeshView ReadStandardForModel(AssetEntry entry, CancellationToken cancellationToken = default)
        => ReadEntry(entry, true, cancellationToken);

    private static MeshView ReadEntry(AssetEntry entry, bool includeModelData, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (entry.ClassId != (int)ClassId.Mesh) throw new InvalidDataException($"Object {entry.PathId} is not a Mesh.");
        return ReadObject(entry.Open(), Common.UnityVersion.Parse(entry.File.UnityVersion), entry.File.UnityVersion,
            entry.File.TargetPlatform, entry.File.Index.Header.Version, entry.File.Index.Header.Endianess != 0,
            entry.File.ResolveExternal, includeModelData, entry.Hints, cancellationToken);
    }

    internal static MeshView ReadObject(IRandomAccessSource objectSource, UnityVersion version, string unityVersion,
        int targetPlatform, uint serializedFileVersion, bool bigEndian,
        Func<string, IRandomAccessSource?>? resolveExternal = null, bool includeModelData = false,
        AssetHints? hints = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(objectSource);
        cancellationToken.ThrowIfCancellationRequested();
        if (!version.AtLeast(2, 6))
            throw new NotSupportedException($"Mesh layout for Unity {unityVersion} is not implemented (2.6+ only).");
        var cursor = new SourceCursor(objectSource, 0, objectSource.Length,
            bigEndian ? ByteOrder.BigEndian : ByteOrder.LittleEndian,
            bufferSize: (int)Math.Min(objectSource.Length, 32768), cancellationToken: cancellationToken);
        if (targetPlatform == -2) cursor.Skip(4 + 2 * (serializedFileVersion < 14 ? 8 : 12));
        var name = cursor.ReadAlignedString();
        var legacyVertices = !version.AtLeast(3, 5);
        var use16BitIndices = !legacyVertices || cursor.ReadInt32() > 0;
        var subMeshes = ReadSubMeshes(cursor, version);
        MeshBlendShapeData? blendShapes = null;
        if (version.AtLeast(4, 1))
        {
            if (includeModelData) blendShapes = MeshBlendShapeData.Read(cursor, version);
            else SkipBlendShapes(cursor, version);
        }
        float[] bindPoses = [];
        if (version.AtLeast(4, 3))
        {
            bindPoses = ReadMatrixArray(cursor, includeModelData);
            SkipArray(cursor, 4); // boneNameHashes
            cursor.Skip(4); // rootBoneNameHash
        }
        var variableWeights = false;
        if (version.AtLeast(2019))
        {
            SkipArray(cursor, 24); // bone AABBs
            var count = cursor.ReadCount(4);
            variableWeights = count != 0;
            cursor.Skip((long)count * 4);
        }
        var compression = cursor.ReadByte();
        if (version.AtLeast(4))
        {
            if (!version.AtLeast(5)) cursor.Skip(1); // streamCompression
            if (hints?.GetBool(MeshLayoutHints.HasBh3HighPrecisionFields) == true)
            {
                cursor.Skip(1); // m_IsReadable
                cursor.Skip(3); // high-precision position / tangent / UV
                cursor.Skip(2); // keepVertices / keepIndices
                if (hints.GetBool(MeshLayoutHints.HasBh3VertexColorSkinning))
                    cursor.Skip(1); // m_VertexColorSkinning
            }
            else
            {
                cursor.Skip(3); // isReadable / keepVertices / keepIndices
            }
            if (hints?.GetBool(MeshLayoutHints.HasCollisionMeshFields) == true)
            {
                cursor.Skip(3); // m_CollisionMeshOnly / m_CollisionMeshBaked / m_CollisionMeshConvex
            }
            if (hints?.GetBool(MeshLayoutHints.HasFullPrecisionVertexPosition) == true)
            {
                cursor.Skip(1); // m_FullPrecisionVertexPosition
            }
        }
        cursor.Align(4);
        bool? packSkinData = null;
        if (hints?.GetBool(MeshLayoutHints.HasPackSkinDataToUv2Uv3) == true)
        {
            // A separately aligned middle field, before indexFormat and indexBufferSize.
            packSkinData = cursor.ReadBoolean();
            cursor.Align(4);
        }
        if (hints?.GetBool(MeshLayoutHints.HasUseForSoftBody) == true)
        {
            cursor.Skip(1); // m_UseForSoftBody
            cursor.Align(4);
        }
        if (HasIndexFormat(version, compression))
        {
            var format = cursor.ReadInt32();
            if (format is not (0 or 1)) throw new InvalidDataException($"Mesh '{name}' has invalid index format {format}.");
            use16BitIndices = format == 0;
        }
        var indices = ReadIndexBuffer(cursor, use16BitIndices);
        int vertexCount;
        float[]? vertices = null, normals = null, uv0 = null;
        var uvDimension = 2;
        MeshSkinData? skin = null;
        VertexDataLayout? layout = null;
        if (legacyVertices)
        {
            (vertexCount, vertices, normals, uv0, skin, bindPoses) = ReadLegacyVertexData(cursor, includeModelData);
        }
        else
        {
            if (hints?.FindBool(MeshLayoutHints.HasLegacySkin) ?? !version.AtLeast(2018, 2))
                skin = ReadSkin(cursor, includeModelData);
            if (version.Major == 3 || (version.Major == 4 && version.Minor <= 2))
                bindPoses = ReadMatrixArray(cursor, includeModelData); // No bone-name hash table here.
            layout = VertexDataReader.Read(ref cursor, version, $"Mesh '{name}'", hints);
            vertexCount = layout.VertexCount;
        }
        var compressed = CompressedData.Read(cursor, version);
        cursor.Skip(24); // AABB
        if (legacyVertices)
        {
            SkipArray(cursor, 4); // colors
            SkipArray(cursor, 4); // collision triangles
            cursor.Skip(4); // collision vertex count
        }
        cursor.Skip(4); // meshUsageFlags
        if (version.AtLeast(2022, 1)) cursor.Skip(4); // cookingOptions
        if (version.AtLeast(5))
        {
            SkipByteArray(cursor);
            SkipByteArray(cursor);
        }
        Vector2? metrics = null;
        if (hints?.FindBool(MeshLayoutHints.HasMetrics) ?? version.AtLeast(2018, 2))
        {
            metrics = new(cursor.ReadSingle(), cursor.ReadSingle());
            if (hints?.GetBool(MeshLayoutHints.HasMeshMetrics2) == true) cursor.Skip(4); // m_MeshMetrics2
        }
        if (hints?.GetBool(MeshLayoutHints.HasBh3MeshOptimizedFlag) == true)
        {
            cursor.Skip(1); // m_MeshOptimized
            cursor.Align(4);
        }
        bool? metricsDirty = null, closeCompression = null, streamingMesh = null;
        if (hints?.GetBool(MeshLayoutHints.HasMetricsDirty) == true)
        { metricsDirty = cursor.ReadBoolean(); cursor.Align(4); }
        if (hints?.GetBool(MeshLayoutHints.HasCloseDynamicCompression) == true)
        { closeCompression = cursor.ReadBoolean(); cursor.Align(4); }
        if (hints?.GetBool(MeshLayoutHints.HasCompressLevelFields) == true)
        {
            cursor.Skip(12); // vertex / normal+tangent / texcoord compression levels
        }
        if (hints?.GetBool(MeshLayoutHints.HasLatePackSkinData) == true)
        {
            cursor.Skip(1); // m_PackSkinDataToUV2UV3
            cursor.Align(4);
        }
        if (hints?.GetBool(MeshLayoutHints.HasBvhFields) == true)
        {
            cursor.Skip(2); // m_BakeBVHData / m_BakeRefittableBVH
            cursor.Align(4);
            var levelCount = cursor.ReadCount(1);
            cursor.Skip(levelCount);
            cursor.Align(4);
            cursor.Skip(8); // m_BakedBVHSize
            var bvhLength = cursor.ReadCount(1);
            cursor.Skip(bvhLength);
            cursor.Align(4);
        }
        if (hints?.GetBool(MeshLayoutHints.HasStreamingMeshFlag) == true)
        { streamingMesh = cursor.ReadBoolean(); cursor.Align(4); }
        long streamOffset = 0;
        uint streamSize = 0;
        var streamPath = string.Empty;
        if (version.AtLeast(2018, 3))
        {
            cursor.Align(4);
            streamOffset = version.AtLeast(2020) ? cursor.ReadInt64() : cursor.ReadUInt32();
            streamSize = cursor.ReadUInt32();
            streamPath = cursor.ReadAlignedString();
            if (streamOffset < 0) throw new InvalidDataException($"Mesh '{name}' has a negative stream offset.");
        }
        if (hints?.GetBool(MeshLayoutHints.HasStreamingMeshFlagAfterStreamData) == true)
        { streamingMesh = cursor.ReadBoolean(); cursor.Align(4); }
        if (hints?.GetBool(MeshLayoutHints.HasBonesPerVertex) == true)
        {
            cursor.Skip(4); // m_BonesPerVertex
        }
        if (version.AtLeast(6000, 2))
        {
            // MeshLodInfo: LodSelectionCurve (slope/bias), level count, then per-submesh level
            // ranges. The data is presentation metadata; parsing it still validates every count.
            cursor.Skip(8);
            _ = cursor.ReadCount(); // m_NumLevels
            var lodSubMeshCount = cursor.ReadCount(4);
            for (var i = 0; i < lodSubMeshCount; i++)
            {
                var levelCount = cursor.ReadCount(8);
                cursor.Skip((long)levelCount * 8);
            }
        }
        IRandomAccessSource? opaqueTrailer = null;
        if (hints?.GetBool(MeshLayoutHints.PreserveOpaqueTail) == true)
        {
            if (cursor.Remaining > 0)
                opaqueTrailer = cursor.ReadSlice(cursor.Remaining, "mesh-opaque-tail");
        }
        else
        {
            var opaqueTrailerSize = hints?.GetInt(MeshLayoutHints.OpaqueTrailerSize) ?? 0;
            ArgumentOutOfRangeException.ThrowIfNegative(opaqueTrailerSize);
            if (opaqueTrailerSize > 0)
            {
                if (cursor.Remaining != opaqueTrailerSize)
                    throw new InvalidDataException(
                        $"Mesh '{name}' has {cursor.Remaining} trailing bytes; the declared opaque trailer is {opaqueTrailerSize}.");
                opaqueTrailer = cursor.ReadSlice(opaqueTrailerSize);
            }
        }
        if (cursor.Remaining != 0)
            throw new InvalidDataException($"Mesh '{name}' layout leaves {cursor.Remaining} bytes at 0x{cursor.Position:X}.");

        var usesExternal = streamPath.Length != 0;
        if (usesExternal && layout is { VertexCount: > 0 })
        {
            var external = resolveExternal?.Invoke(streamPath)
                ?? throw new FileNotFoundException($"Mesh vertex stream '{streamPath}' was not found.", streamPath);
            SourceGuard.ValidateRange(streamOffset, streamSize, external.Length);
            layout.Data = external.Slice(streamOffset, streamSize);
        }
        if (layout is { VertexCount: > 0 } && layout.Data.Length > 0)
        {
            (vertices, normals, uv0, uvDimension, skin) = ReadVertexChannels(layout, version, bigEndian,
                includeModelData, compressed, skin,
                hints?.FindBool(MeshLayoutHints.HasBlendWeightChannels) ?? version.AtLeast(2018, 2),
                hints?.GetBool(MeshLayoutHints.HasPackedNormals101010) == true, cancellationToken);
        }
        if (compressed.Vertices.NumItems > 0)
        {
            if (compressed.Vertices.NumItems % 3 != 0) throw new InvalidDataException("Compressed positions are not XYZ triples.");
            vertexCount = ArrayCapacity.Length(compressed.Vertices.NumItems / 3);
            vertices = compressed.Vertices.UnpackFloats(3, 12, cancellationToken: cancellationToken);
        }
        if (compressed.Normals.NumItems > 0)
            normals = UnpackNormals(compressed.Normals, compressed.NormalSigns, vertexCount, cancellationToken);
        if (compressed.Uv.NumItems > 0)
        {
            var packedUv = UnpackUv0(compressed.Uv, compressed.UvInfo, vertexCount, out var packedDimension, cancellationToken);
            if (packedUv is not null) { uv0 = packedUv; uvDimension = packedDimension; }
        }
        if (compressed.Triangles.NumItems > 0) indices = compressed.Triangles.UnpackUnsigned(cancellationToken);
        if (includeModelData)
        {
            if (compressed.BindPoses is { NumItems: > 0 } poses)
            {
                if (poses.NumItems % 16 != 0) throw new InvalidDataException("Compressed bind poses are not matrices.");
                bindPoses = poses.UnpackFloats(16, 64, cancellationToken: cancellationToken);
            }
            // Unity serializes Matrix4x4 as e00..e03, e10..e13, ... (row-major); glTF MAT4 and the
            // Unity runtime consume the same values column-major. Every Unity version, not only
            // GI/GPU-order assets, therefore needs this canonicalization.
            CanonicalizeBindPoses(bindPoses, name);
            if (compressed.Weights.NumItems > 0)
                skin = UnpackSkin(compressed.Weights, compressed.Bones, vertexCount, cancellationToken);
            else if (compressed.Bones.NumItems > 0)
                throw new InvalidDataException("Compressed skin contains bones but no weights.");
            if (variableWeights)
                throw new NotSupportedException("Variable bone-count encoding is not decoded; refusing to export a truncated four-influence model.");
            if (skin is not null && (skin.Weights.Length != (long)vertexCount * skin.Dimension ||
                skin.Weights.Length != skin.BoneIndices.Length))
                throw new InvalidDataException("Mesh skin does not match its vertex count.");
        }
        if (vertexCount == 0) throw new EmptyAssetException($"Mesh '{name}' has no vertices.");
        if (vertices is null || vertices.Length != (long)vertexCount * 3)
            throw new InvalidDataException($"Mesh '{name}' has no complete position data.");
        if (normals is not null && normals.Length != (long)vertexCount * 3)
            throw new InvalidDataException($"Mesh '{name}' normal count does not match its vertices.");
        if (uv0 is not null && uv0.Length != (long)vertexCount * uvDimension)
            throw new InvalidDataException($"Mesh '{name}' UV count does not match its vertices.");
        var mesh = new MeshView(name, vertexCount, vertices, normals, uv0, uvDimension, indices,
            use16BitIndices, subMeshes, usesExternal, unityVersion)
        {
            BindPoses = bindPoses, Skin = skin, BlendShapes = blendShapes,
            HasVariableBoneWeights = variableWeights, Compression = compression,
            UsesCompressedGeometry = compressed.HasGeometry,
            PackSkinDataToUv2Uv3 = packSkinData, CurrentChannels = layout?.CurrentChannels,
            Metrics = metrics, MetricsDirty = metricsDirty, CloseDynamicCompression = closeCompression,
            IsStreamingMesh = streamingMesh, SerializedBytesConsumed = cursor.Position,
            OpaqueTrailer = opaqueTrailer,
        };
        mesh.ValidateSubMeshes(cancellationToken);
        return mesh;
    }

    private static void CanonicalizeBindPoses(float[] values, string name)
    {
        if (values.Length % 16 != 0)
            throw new InvalidDataException($"Mesh '{name}' bind poses are not complete 4x4 matrices.");
        for (var i = 0; i < values.Length; i += 16)
        {
            for (var row = 0; row < 4; row++)
                for (var col = row + 1; col < 4; col++)
                    (values[i + col * 4 + row], values[i + row * 4 + col]) =
                        (values[i + row * 4 + col], values[i + col * 4 + row]);
            if (Math.Abs(values[i + 3]) > 1e-6 || Math.Abs(values[i + 7]) > 1e-6 ||
                Math.Abs(values[i + 11]) > 1e-6 || Math.Abs(values[i + 15] - 1) > 1e-6)
                throw new InvalidDataException(
                    $"Mesh '{name}' bind pose {i / 16} is not affine after row-major canonicalization.");
        }
    }

    private static bool HasIndexFormat(UnityVersion version, byte compression)
        => version.AtLeast(2017, 4) || (version.Major == 2017 && version.Minor == 3 &&
            (compression == 0 || version.Patch > 1 ||
             (version.Patch == 1 && version.ReleaseType == 'p' && version.ReleaseNumber >= 1)));

    private void ValidateSubMeshes(CancellationToken cancellationToken)
    {
        // Reader already validated once; the exporter reuses the result instead of rescanning
        // every index of a large mesh a second time.
        if (Volatile.Read(ref _subMeshesValidated) != 0) return;
        var stride = Use16BitIndices ? 2 : 4;
        foreach (var sub in SubMeshes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (sub.FirstByte < 0 || sub.FirstByte % stride != 0 || sub.IndexCount < 0 || sub.BaseVertex < 0 ||
                sub.FirstVertex < 0 || sub.VertexCount < 0 || sub.FirstVertex > VertexCount ||
                sub.VertexCount > VertexCount - sub.FirstVertex)
                throw new InvalidDataException($"Mesh '{Name}' has an invalid submesh offset/count/baseVertex.");
            var first = sub.FirstByte / stride;
            if (first > Indices.Length || sub.IndexCount > Indices.Length - first)
                throw new InvalidDataException($"Mesh '{Name}' submesh exceeds its index buffer.");
            if (sub.Topology is < 0 or > 5) throw new NotSupportedException($"Mesh topology {sub.Topology} is unknown.");
            if ((sub.Topology == 0 && sub.IndexCount % 3 != 0) || (sub.Topology == 2 && sub.IndexCount % 4 != 0) ||
                (sub.Topology == 3 && sub.IndexCount % 2 != 0))
                throw new InvalidDataException($"Mesh '{Name}' has an incomplete primitive.");
            for (var i = 0; i < sub.IndexCount; i++)
            {
                if ((i & 1023) == 0) cancellationToken.ThrowIfCancellationRequested();
                if ((long)Indices[first + i] + sub.BaseVertex >= VertexCount)
                    throw new InvalidDataException($"Mesh '{Name}' index/baseVertex is outside its vertices.");
            }
        }
        Volatile.Write(ref _subMeshesValidated, 1);
    }

}

