using UnityAssetExplorer.Core.Assets.Common;
using UnityAssetExplorer.Core.IO.Buffers;

namespace UnityAssetExplorer.Core.Assets.Mesh;

public sealed partial class MeshView
{
    private static MeshSubMesh[] ReadSubMeshes(SourceCursor cursor, UnityVersion version)
    {
        var stride = version.Major < 3 ? 16 : version.Major == 3 || version.AtLeast(2017, 3) ? 48 : 44;
        var count = cursor.ReadCount(stride);
        var meshes = new MeshSubMesh[ArrayCapacity.Length(count)];
        for (var i = 0; i < count; i++)
        {
            var first = cursor.ReadInt32();
            var size = cursor.ReadInt32();
            var topology = cursor.ReadInt32();
            if (version.Major < 4) cursor.Skip(4); // triangleCount
            var baseVertex = version.AtLeast(2017, 3) ? cursor.ReadInt32() : 0;
            var firstVertex = 0;
            var vertexCount = 0;
            if (version.AtLeast(3))
            {
                firstVertex = cursor.ReadInt32();
                vertexCount = cursor.ReadInt32();
                cursor.Skip(24);
            }
            meshes[i] = new(first, size, topology, baseVertex, firstVertex, vertexCount);
        }
        return meshes;
    }

    private static uint[] ReadIndexBuffer(SourceCursor cursor, bool use16BitIndices)
    {
        var stride = use16BitIndices ? 2 : 4;
        var byteSize = cursor.ReadCount();
        if (byteSize % stride != 0) throw new InvalidDataException("Mesh index bytes are not a multiple of the index stride.");
        var indices = new uint[ArrayCapacity.Length(byteSize / stride)];
        for (var i = 0; i < indices.Length; i++) indices[i] = use16BitIndices ? cursor.ReadUInt16() : cursor.ReadUInt32();
        if (use16BitIndices) cursor.Align(4);
        return indices;
    }

    private static (int Count, float[] Positions, float[]? Normals, float[]? Uv,
        MeshSkinData? Skin, float[] BindPoses) ReadLegacyVertexData(SourceCursor cursor, bool model)
    {
        var count = cursor.ReadCount(12);
        var positions = ReadFloatArray(cursor, (long)count * 3);
        var skin = ReadSkin(cursor, model);
        var poses = ReadMatrixArray(cursor, model);
        var uvCount = cursor.ReadCount(8);
        var uv = ReadFloatArray(cursor, (long)uvCount * 2);
        SkipArray(cursor, 8); // UV1
        SkipArray(cursor, 16); // tangents (2.6+)
        var normalCount = cursor.ReadCount(12);
        var normals = ReadFloatArray(cursor, (long)normalCount * 3);
        return (count, positions, normals.Length == 0 ? null : normals, uv.Length == 0 ? null : uv, skin, poses);
    }

    private static (float[]? Positions, float[]? Normals, float[]? Uv, int UvDimension, MeshSkinData? Skin)
        ReadVertexChannels(VertexDataLayout layout, UnityVersion version, bool bigEndian, bool model,
            CompressedData compressed, MeshSkinData? skin, bool hasBlendWeightChannels, bool packedNormals101010,
            CancellationToken ct)
    {
        bool Has(int channel) => channel < layout.Channels.Length && layout.Channels[channel].Dimension > 0;
        var uvChannel = layout.AttributeOrder == VertexAttributeOrder.TangentBeforeColor ? 4 : 3;
        var positions = compressed.Vertices.NumItems == 0 && Has(0)
            ? VertexChannelReader.ReadFloats(layout, 0, version, bigEndian, 3, ct) : null;
        var normals = compressed.Normals.NumItems == 0 && Has(1)
            ? packedNormals101010 && layout.Channels[1].Dimension == 1
                ? VertexChannelReader.ReadPackedNormals101010(layout, 1, version, bigEndian, ct)
                : VertexChannelReader.ReadFloats(layout, 1, version, bigEndian, 3, ct)
            : null;
        var uv = (compressed.Uv.NumItems == 0 || (compressed.UvInfo != 0 && (compressed.UvInfo & 4) == 0)) && Has(uvChannel)
            ? VertexChannelReader.ReadFloats(layout, uvChannel, version, bigEndian, cancellationToken: ct) : null;
        var uvDimension = uv is null ? 0 : layout.Channels[uvChannel].Dimension;
        if (model && hasBlendWeightChannels && compressed.Weights.NumItems == 0)
        {
            // Unity 6.2+ may omit a constant all-one weight channel for rigidly skinned meshes;
            // the remaining single bone index per vertex then carries the whole influence.
            if (Has(13) && !Has(12))
            {
                if (layout.Channels[13].Dimension != 1)
                    throw new InvalidDataException("Mesh has bone indices but no weights for more than one influence.");
                var weights = new float[layout.VertexCount];
                Array.Fill(weights, 1f);
                skin = new(weights, VertexChannelReader.ReadUnsigned(layout, 13, version, bigEndian, ct), 1);
            }
            else
            {
                if (Has(12) != Has(13)) throw new InvalidDataException("Mesh has only one of the weight/bone-index channels.");
                if (Has(12))
                {
                    if (layout.Channels[12].Dimension != layout.Channels[13].Dimension)
                        throw new InvalidDataException("Mesh weight/bone-index channel dimensions differ.");
                    skin = new(VertexChannelReader.ReadFloats(layout, 12, version, bigEndian, cancellationToken: ct),
                        VertexChannelReader.ReadUnsigned(layout, 13, version, bigEndian, ct), layout.Channels[12].Dimension);
                }
            }
        }
        return (positions, normals, uv, uvDimension, skin);
    }

    private static float[] ReadFloatArray(SourceCursor cursor, long count)
    {
        cursor.ValidateCount(count, 4);
        var values = new float[ArrayCapacity.Length(count)];
        for (var i = 0; i < values.Length; i++) values[i] = cursor.ReadSingle();
        return values;
    }

    private static float[] ReadMatrixArray(SourceCursor cursor, bool include)
    {
        var count = cursor.ReadCount(64);
        if (include) return ReadFloatArray(cursor, (long)count * 16);
        cursor.Skip((long)count * 64);
        return [];
    }

    private static MeshSkinData? ReadSkin(SourceCursor cursor, bool include)
    {
        var count = cursor.ReadCount(32);
        if (!include || count == 0) { cursor.Skip((long)count * 32); return null; }
        var weights = new float[ArrayCapacity.Length((long)count * 4)];
        var bones = new uint[weights.Length];
        for (var i = 0; i < count; i++)
        {
            for (var d = 0; d < 4; d++) weights[i * 4 + d] = cursor.ReadSingle();
            for (var d = 0; d < 4; d++) bones[i * 4 + d] = cursor.ReadUInt32();
        }
        return new(weights, bones, 4);
    }

    private static void SkipArray(SourceCursor cursor, int stride)
        => cursor.Skip((long)cursor.ReadCount(stride) * stride);

    private static void SkipByteArray(SourceCursor cursor)
    {
        SkipArray(cursor, 1);
        cursor.Align(4);
    }

    private static void SkipBlendShapes(SourceCursor cursor, UnityVersion version)
    {
        if (version.AtLeast(4, 3))
        {
            SkipArray(cursor, 40);
            var count = cursor.ReadCount(12);
            for (var i = 0; i < count; i++) { cursor.Skip(10); cursor.Align(4); }
            count = cursor.ReadCount(16);
            for (var i = 0; i < count; i++) { cursor.ReadAlignedString(); cursor.Skip(12); }
            SkipArray(cursor, 4);
        }
        else
        {
            var count = cursor.ReadCount(38);
            for (var i = 0; i < count; i++) { cursor.ReadAlignedString(); cursor.Skip(34); }
            cursor.Align(4);
            SkipArray(cursor, 40);
        }
    }
}
