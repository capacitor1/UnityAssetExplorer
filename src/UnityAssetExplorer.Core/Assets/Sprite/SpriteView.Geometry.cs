using System.Numerics;
using UnityAssetExplorer.Core.Assets.Common;
using UnityAssetExplorer.Core.IO;
using UnityAssetExplorer.Core.IO.Buffers;

namespace UnityAssetExplorer.Core.Assets.Sprite;

public sealed partial class SpriteView
{
    private static SpriteBlendShapeData ReadBlendShapes(SourceCursor cursor, IRandomAccessSource source,
        int baseVertexCount, CancellationToken ct)
    {
        var start = cursor.Position;
        const int RenderTailBytes = 56; // rect, two offsets, settings, UV transform, downscale
        var vertices = cursor.ReadCount(40, 12 + RenderTailBytes);
        for (var i = 0; i < vertices; i++)
        {
            ct.ThrowIfCancellationRequested();
            cursor.Skip(36); // position/normal/tangent deltas remain in the source slice
            if (cursor.ReadUInt32() >= baseVertexCount)
                throw new InvalidDataException("Sprite blend-shape vertex index is outside its base geometry.");
        }
        var frames = cursor.ReadCount(12, 8 + RenderTailBytes);
        for (var i = 0; i < frames; i++)
        {
            ct.ThrowIfCancellationRequested();
            var first = cursor.ReadUInt32();
            var count = cursor.ReadUInt32();
            cursor.Skip(2); // hasNormals/hasTangents
            cursor.Align(4);
            if (first > vertices || count > vertices - first)
                throw new InvalidDataException("Sprite blend-shape frame is outside its vertex table.");
        }
        var channels = cursor.ReadCount(16, 4 + RenderTailBytes);
        for (var i = 0; i < channels; i++)
        {
            ct.ThrowIfCancellationRequested();
            cursor.ReadAlignedString();
            cursor.ReadUInt32(); // name hash
            var first = cursor.ReadInt32();
            var count = cursor.ReadInt32();
            if (first < 0 || count < 0 || first > frames || count > frames - first)
                throw new InvalidDataException("Sprite blend-shape channel is outside its frame table.");
        }
        var weights = cursor.ReadCount(4, RenderTailBytes);
        if (weights != frames) throw new InvalidDataException("Sprite blend-shape frames and full weights have different counts.");
        cursor.Skip((long)weights * 4);
        cursor.Align(4);
        return new(source.Slice(start, cursor.Position - start, "Sprite blend shapes"), vertices, frames, channels, weights);
    }

    private readonly record struct SpriteSubMesh(int FirstByte, int IndexCount, int Topology,
        int BaseVertex, int FirstVertex, int VertexCount);

    private static SpriteSubMesh[] ReadSubMeshes(SourceCursor cursor, UnityVersion version)
    {
        var count = cursor.ReadCount(version.AtLeast(2017, 3) ? 48 : 44);
        var meshes = new SpriteSubMesh[ArrayCapacity.Length(count)];
        for (var i = 0; i < count; i++)
        {
            var first = cursor.ReadInt32(); var size = cursor.ReadInt32(); var topology = cursor.ReadInt32();
            var baseVertex = version.AtLeast(2017, 3) ? cursor.ReadInt32() : 0;
            var firstVertex = cursor.ReadInt32(); var vertexCount = cursor.ReadInt32();
            cursor.Skip(24);
            meshes[i] = new(first, size, topology, baseVertex, firstVertex, vertexCount);
        }
        return meshes;
    }

    private static SpriteGeometry ReadGeometry(VertexDataLayout layout, IRandomAccessSource indices,
        SpriteSubMesh[] subMeshes, UnityVersion version, bool bigEndian, CancellationToken ct)
    {
        var xy = VertexChannelReader.ReadFloats(layout, 0, version, bigEndian, 2, ct);
        var positions = new Vector2[ArrayCapacity.Length(layout.VertexCount)];
        for (var i = 0; i < positions.Length; i++) positions[i] = new(xy[i * 2], xy[i * 2 + 1]);
        long count = 0;
        foreach (var sub in subMeshes)
        {
            if (sub.Topology != 0) throw new NotSupportedException($"Tight Sprite topology {sub.Topology} is not triangles.");
            if (sub.FirstByte < 0 || sub.FirstByte % 2 != 0 || sub.IndexCount < 0 || sub.IndexCount % 3 != 0 ||
                sub.BaseVertex < 0 || sub.FirstVertex < 0 || sub.FirstVertex > layout.VertexCount ||
                sub.VertexCount < 0 || sub.VertexCount > layout.VertexCount - sub.FirstVertex ||
                sub.FirstByte > indices.Length || (long)sub.IndexCount * 2 > indices.Length - sub.FirstByte)
                throw new InvalidDataException("Tight Sprite submesh has an invalid vertex/index range.");
            count = checked(count + sub.IndexCount);
        }
        var triangles = new uint[ArrayCapacity.Length(count)];
        var cursor = new SourceCursor(indices, 0, indices.Length,
            bigEndian ? ByteOrder.BigEndian : ByteOrder.LittleEndian,
            bufferSize: (int)Math.Min(indices.Length, 32 << 10), cancellationToken: ct);
        var output = 0;
        foreach (var sub in subMeshes)
        {
            cursor.Position = sub.FirstByte;
            for (var i = 0; i < sub.IndexCount; i++)
            {
                var index = (long)cursor.ReadUInt16() + sub.BaseVertex;
                if (index >= positions.Length) throw new InvalidDataException("Tight Sprite index/baseVertex exceeds its vertices.");
                triangles[output++] = (uint)index;
            }
        }
        return new(positions, triangles);
    }

    private static void ValidateTriangles(int vertexCount, uint[] indices)
    {
        if (indices.Length % 3 != 0) throw new InvalidDataException("Tight Sprite has an incomplete triangle.");
        foreach (var index in indices)
            if (index >= vertexCount) throw new InvalidDataException("Tight Sprite index is outside its vertices.");
    }
}
