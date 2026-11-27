using System.Numerics;
using UnityAssetExplorer.Core.Assets.Common;
using UnityAssetExplorer.Core.IO.Buffers;

namespace UnityAssetExplorer.Core.Assets.Mesh;

public sealed record MeshSkinData(float[] Weights, uint[] BoneIndices, int Dimension);
public readonly record struct MeshShapeVertex(Vector3 Position, Vector3 Normal, Vector3 Tangent, uint Index);
public readonly record struct MeshShapeFrame(uint FirstVertex, uint VertexCount, bool HasNormals, bool HasTangents);
public sealed record MeshShapeChannel(string Name, uint NameHash, int FrameIndex, int FrameCount);
public sealed record MeshBlendShapeData(
    MeshShapeVertex[] Vertices, MeshShapeFrame[] Frames, MeshShapeChannel[] Channels, float[] FullWeights)
{
    internal static MeshBlendShapeData Read(SourceCursor cursor, UnityVersion version)
    {
        if (!version.AtLeast(4, 3)) return ReadLegacy(cursor);
        var count = cursor.ReadCount(40);
        var vertices = new MeshShapeVertex[ArrayCapacity.Length(count)];
        for (var i = 0; i < count; i++)
            vertices[i] = new(ReadVector(cursor), ReadVector(cursor), ReadVector(cursor), cursor.ReadUInt32());
        count = cursor.ReadCount(12);
        var frames = new MeshShapeFrame[ArrayCapacity.Length(count)];
        for (var i = 0; i < count; i++)
        {
            var first = cursor.ReadUInt32();
            var size = cursor.ReadUInt32();
            var normals = cursor.ReadBoolean();
            var tangents = cursor.ReadBoolean();
            cursor.Align(4);
            if (first > vertices.Length || size > vertices.Length - first)
                throw new InvalidDataException("Blend-shape frame is outside its vertex table.");
            frames[i] = new(first, size, normals, tangents);
        }
        count = cursor.ReadCount(16);
        var channels = new MeshShapeChannel[ArrayCapacity.Length(count)];
        for (var i = 0; i < count; i++)
        {
            var name = cursor.ReadAlignedString();
            var hash = cursor.ReadUInt32();
            var first = cursor.ReadInt32();
            var size = cursor.ReadInt32();
            if (first < 0 || size < 0 || first > frames.Length || size > frames.Length - first)
                throw new InvalidDataException("Blend-shape channel is outside its frame table.");
            channels[i] = new(name, hash, first, size);
        }
        count = cursor.ReadCount(4);
        var weights = new float[ArrayCapacity.Length(count)];
        for (var i = 0; i < count; i++) weights[i] = cursor.ReadSingle();
        if (weights.Length != frames.Length)
            throw new InvalidDataException("Blend-shape frames and full weights have different counts.");
        return new(vertices, frames, channels, weights);
    }
    private static Vector3 ReadVector(SourceCursor cursor)
        => new(cursor.ReadSingle(), cursor.ReadSingle(), cursor.ReadSingle());

    private static MeshBlendShapeData ReadLegacy(SourceCursor cursor)
    {
        var count = cursor.ReadCount(38);
        var frames = new MeshShapeFrame[ArrayCapacity.Length(count)];
        var channels = new MeshShapeChannel[frames.Length];
        var weights = new float[frames.Length];
        for (var i = 0; i < count; i++)
        {
            var name = cursor.ReadAlignedString();
            var first = cursor.ReadUInt32();
            var size = cursor.ReadUInt32();
            cursor.Skip(24); // legacy AABB deltas
            frames[i] = new(first, size, cursor.ReadBoolean(), cursor.ReadBoolean());
            channels[i] = new(name, 0, i, 1);
            weights[i] = 100; // Legacy shapes have one full-weight frame, no channel weight table.
        }
        cursor.Align(4);
        count = cursor.ReadCount(40);
        var vertices = new MeshShapeVertex[ArrayCapacity.Length(count)];
        for (var i = 0; i < count; i++)
            vertices[i] = new(ReadVector(cursor), ReadVector(cursor), ReadVector(cursor), cursor.ReadUInt32());
        foreach (var frame in frames)
            if (frame.FirstVertex > vertices.Length || frame.VertexCount > vertices.Length - frame.FirstVertex)
                throw new InvalidDataException("Legacy blend-shape frame is outside its vertex table.");
        return new(vertices, frames, channels, weights);
    }
}
