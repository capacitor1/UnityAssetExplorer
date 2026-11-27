using System.Buffers.Binary;
using System.Buffers;
using System.Numerics;
using UnityAssetExplorer.Core.Assets.Common;
using UnityAssetExplorer.Core.Assets.Mesh;
using UnityAssetExplorer.Core.IO;
using UnityAssetExplorer.Core.IO.Cache;

namespace UnityAssetExplorer.Core.Assets.GameObject;

/// <summary>Converts one Mesh into reusable routed glTF data; never copies a whole model.</summary>
internal static class GltfGeometryBuilder
{
    public static PreparedGltfGeometry Prepare(MeshView mesh, Func<string, RoutedCacheStream> create,
        Func<RoutedCacheStream, IRandomAccessSource> complete, CancellationToken ct)
    {
        if (mesh.VertexCount <= 0) throw new EmptyAssetException("Mesh has no vertices.");
        var attributes = new Dictionary<string, Descriptor>(StringComparer.Ordinal);
        var subMeshes = new List<(int Slot, int Mode, Descriptor Indices)>();
        var targets = new List<Dictionary<string, Descriptor>>();
        var morphChannels = new List<GltfMorphChannel>();
        Descriptor? bindPoses = null;
        uint maxJoint = 0;
        using var stream = create("model-mesh");
        // Small Live2D meshes should not each allocate a 64 KiB FileStream buffer. Bulk vertex
        // writes still use the pooled 64 KiB conversion buffer and bypass this small I/O buffer.
        {
            var positionDimension = Dimension(mesh.Vertices, mesh.VertexCount, 3);
            attributes.Add("POSITION", Floats(stream, mesh.Vertices, positionDimension, 3, mesh.VertexCount,
                "VEC3", GltfFloatConversion.MirrorX, true, ct));
            if (mesh.Normals is { } normals)
                attributes.Add("NORMAL", Floats(stream, normals, Dimension(normals, mesh.VertexCount, 3), 3,
                    mesh.VertexCount, "VEC3", GltfFloatConversion.Normal, false, ct));
            if (mesh.Uv0 is { } uv)
                attributes.Add("TEXCOORD_0", Floats(stream, uv, mesh.Uv0Dimension, 2, mesh.VertexCount,
                    "VEC2", GltfFloatConversion.Uv, false, ct));
            for (var slot = 0; slot < mesh.SubMeshes.Count; slot++)
            {
                ct.ThrowIfCancellationRequested();
                var sub = mesh.SubMeshes[slot];
                if (sub.IndexCount == 0) continue;
                Align(stream);
                var start = stream.Position;
                var count = 0;
                uint min = uint.MaxValue, max = 0;
                IEnumerable<uint> Counted()
                {
                    foreach (var index in Indices(mesh, sub))
                    { count = checked(count + 1); min = Math.Min(min, index); max = Math.Max(max, index); yield return index; }
                }
                GltfArrayWriter.UInts(stream, Counted(), false, ct);
                if (count == 0) continue; // Degenerate strips contain no geometric triangles.
                subMeshes.Add((slot, sub.Topology switch { 3 => 1, 4 => 3, 5 => 0, _ => 4 },
                    new(start, stream.Position - start, count, "SCALAR", 5125, 34963, [min], [max])));
            }
            if (mesh.Skin is { } skin)
            {
                if (mesh.HasVariableBoneWeights)
                    throw new NotSupportedException("Variable bone-count skin data is not decoded; refusing to truncate to four influences.");
                if (skin.Dimension is < 1 or > 4 || skin.Weights.Length != (long)mesh.VertexCount * skin.Dimension ||
                    skin.Weights.Length != skin.BoneIndices.Length)
                    throw new InvalidDataException("Mesh skin dimensions do not match its vertices.");
                Align(stream);
                var start = stream.Position;
                IEnumerable<uint> Joints()
                {
                    for (var vertex = 0; vertex < mesh.VertexCount; vertex++)
                        for (var axis = 0; axis < 4; axis++)
                        {
                            // Inactive slots may carry Unity's -1 sentinel. They have no influence;
                            // keep them as zero joints instead of treating them as live UInt32 IDs.
                            var joint = axis < skin.Dimension && skin.Weights[vertex * skin.Dimension + axis] > 0
                                ? skin.BoneIndices[vertex * skin.Dimension + axis] : 0;
                            maxJoint = Math.Max(maxJoint, joint); yield return joint;
                        }
                }
                GltfArrayWriter.UInts(stream, Joints(), true, ct);
                attributes.Add("JOINTS_0", new(start, stream.Position - start, mesh.VertexCount, "VEC4", 5123, 34962));
                Align(stream); start = stream.Position;
                WriteWeights(stream, skin, mesh.VertexCount, ct);
                attributes.Add("WEIGHTS_0", new(start, stream.Position - start, mesh.VertexCount, "VEC4", 5126, 34962));
                if (mesh.BindPoses.Length == 0 || mesh.BindPoses.Length % 16 != 0)
                    throw new InvalidDataException("Skinned mesh has no valid bind-pose matrices.");
                bindPoses = Floats(stream, mesh.BindPoses, 16, 16, mesh.BindPoses.Length / 16,
                    "MAT4", GltfFloatConversion.Matrix, false, ct) with { Target = null };
            }
            if (mesh.BlendShapes is { } shapes)
            {
                foreach (var channel in shapes.Channels)
                {
                    // FrameIndex/FrameCount come from serialized data; validate both before indexing
                    // so a corrupt table cannot escape as an unhandled IndexOutOfRangeException.
                    if (channel.FrameIndex < 0 || channel.FrameCount < 0 ||
                        channel.FrameIndex > shapes.Frames.Length ||
                        channel.FrameCount > shapes.Frames.Length - channel.FrameIndex ||
                        channel.FrameCount > shapes.FullWeights.Length - channel.FrameIndex)
                        throw new InvalidDataException("Morph channel is outside its frame/weight table.");
                    var firstTarget = targets.Count;
                    var weights = new float[channel.FrameCount];
                    for (var i = 0; i < channel.FrameCount; i++)
                    {
                        ct.ThrowIfCancellationRequested();
                        var frameIndex = channel.FrameIndex + i;
                        var frame = shapes.Frames[frameIndex];
                        var weight = shapes.FullWeights[frameIndex];
                        if (!float.IsFinite(weight) || weight <= 0 || (i > 0 && weight <= weights[i - 1]))
                            throw new NotSupportedException("Morph frame weights must be positive and increasing; refusing an incorrect in-between conversion.");
                        weights[i] = weight;
                        var frameVertices = shapes.Vertices.AsSpan((int)frame.FirstVertex, (int)frame.VertexCount);
                        // Unity serializes frame vertices in index order; only sort the rare unsorted
                        // case instead of copying and sorting every frame unconditionally.
                        MeshShapeVertex[] ordered;
                        ReadOnlySpan<MeshShapeVertex> vertices;
                        if (IsSortedByIndex(frameVertices))
                        {
                            vertices = frameVertices;
                        }
                        else
                        {
                            ordered = frameVertices.ToArray();
                            Array.Sort(ordered, static (a, b) => a.Index.CompareTo(b.Index));
                            vertices = ordered;
                        }
                        for (var v = 0; v < vertices.Length; v++)
                            if (vertices[v].Index >= mesh.VertexCount || (v > 0 && vertices[v].Index == vertices[v - 1].Index))
                                throw new InvalidDataException("Morph frame has an out-of-range or repeated vertex index.");
                        var target = new Dictionary<string, Descriptor>(StringComparer.Ordinal)
                        { ["POSITION"] = Morph(stream, vertices, mesh.VertexCount, false, ct) };
                        if (frame.HasNormals && attributes.ContainsKey("NORMAL"))
                            target.Add("NORMAL", Morph(stream, vertices, mesh.VertexCount, true, ct));
                        targets.Add(target);
                    }
                    morphChannels.Add(new(channel.Name, channel.NameHash, firstTarget, weights));
                }
            }
        }
        var source = complete(stream);
        GltfAccessorData Wrap(Descriptor d) => new(source.Slice(d.Offset, d.Length), d.Count, d.Type,
            d.ComponentType, d.Target, d.Min, d.Max);
        return new(mesh.Name, mesh.VertexCount, attributes.ToDictionary(static p => p.Key, p => Wrap(p.Value), StringComparer.Ordinal),
            subMeshes.Select(p => new PreparedGltfSubMesh(p.Slot, p.Mode, Wrap(p.Indices))).ToArray(),
            targets.Select(t => new PreparedGltfMorphTarget(t.ToDictionary(static p => p.Key, p => Wrap(p.Value), StringComparer.Ordinal))).ToArray(),
            morphChannels, bindPoses is null ? null : Wrap(bindPoses), maxJoint);
    }

    private static int Dimension(float[] values, int count, int minimum)
    {
        if (values.Length % count != 0 || values.Length / count < minimum)
            throw new InvalidDataException("Vertex attribute dimensions do not match the vertex count.");
        return values.Length / count;
    }

    private static Descriptor Floats(Stream output, float[] values, int sourceDimension, int dimension, int count,
        string type, GltfFloatConversion conversion, bool bounds, CancellationToken ct)
    {
        if (sourceDimension <= 0 || (long)count * sourceDimension > values.Length)
            throw new InvalidDataException("Vertex attribute is shorter than its dimensions require.");
        Align(output);
        var offset = output.Position;
        GltfArrayWriter.Floats(output, values, sourceDimension, dimension, count, conversion, ct);
        double[]? min = null, max = null;
        if (bounds)
        {
            min = [double.MaxValue, double.MaxValue, double.MaxValue];
            max = [double.MinValue, double.MinValue, double.MinValue];
            for (var i = 0; i < count; i++)
                for (var axis = 0; axis < 3; axis++)
                {
                    var v = values[i * sourceDimension + axis] * (axis == 0 ? -1 : 1);
                    min[axis] = Math.Min(min[axis], v); max[axis] = Math.Max(max[axis], v);
                }
        }
        return new(offset, output.Position - offset, count, type, 5126, 34962, min, max);
    }

    internal static IEnumerable<uint> Indices(MeshView mesh, MeshSubMesh sub)
    {
        var stride = mesh.Use16BitIndices ? 2 : 4;
        if (sub.FirstByte < 0 || sub.FirstByte % stride != 0 || sub.IndexCount < 0 || sub.BaseVertex < 0)
            throw new InvalidDataException("Submesh has an invalid index offset/count/baseVertex.");
        var first = sub.FirstByte / stride;
        if (first > mesh.Indices.Length || sub.IndexCount > mesh.Indices.Length - first)
            throw new InvalidDataException("Submesh index range exceeds its index buffer.");
        uint At(int index)
        {
            var value = (long)mesh.Indices[first + index] + sub.BaseVertex;
            if (value >= mesh.VertexCount) throw new InvalidDataException("Submesh index/baseVertex exceeds the vertex count.");
            return (uint)value;
        }
        if (sub.Topology is 0 or 2)
        {
            var size = sub.Topology == 0 ? 3 : 4;
            if (sub.IndexCount % size != 0) throw new InvalidDataException("Submesh has an incomplete triangle/quad.");
            for (var i = 0; i < sub.IndexCount; i += size)
            {
                yield return At(i + 2); yield return At(i + 1); yield return At(i);
                if (size == 4) { yield return At(i + 3); yield return At(i + 2); yield return At(i); }
            }
        }
        else if (sub.Topology == 1)
        {
            for (var i = 0; i + 2 < sub.IndexCount; i++)
            {
                var a = At(i); var b = At(i + 1); var c = At(i + 2);
                if (a == b || b == c || a == c) continue;
                yield return c; yield return (i & 1) == 0 ? b : a; yield return (i & 1) == 0 ? a : b;
            }
        }
        else if (sub.Topology is 3 or 4 or 5)
        {
            if (sub.Topology == 3 && sub.IndexCount % 2 != 0) throw new InvalidDataException("Submesh has an incomplete line.");
            for (var i = 0; i < sub.IndexCount; i++) yield return At(i);
        }
        else throw new NotSupportedException($"Unknown mesh topology {sub.Topology}.");
    }

    private static void WriteWeights(Stream output, MeshSkinData skin, int vertexCount, CancellationToken ct)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(1 << 16);
        var used = 0;
        try
        {
            for (var v = 0; v < vertexCount; v++)
            {
                if ((v & 1023) == 0) ct.ThrowIfCancellationRequested();
                var sum = 0d;
                for (var axis = 0; axis < skin.Dimension; axis++)
                {
                    var w = skin.Weights[v * skin.Dimension + axis];
                    if (!float.IsFinite(w) || w < 0) throw new InvalidDataException("Skin weight is negative/nonfinite.");
                    sum += w;
                }
                if (!(sum > 0)) throw new InvalidDataException("Skinned vertex has zero total influence.");
                var data = buffer.AsSpan(used, 16);
                for (var axis = 0; axis < 4; axis++)
                    BinaryPrimitives.WriteSingleLittleEndian(data[(axis * 4)..], axis < skin.Dimension ?
                        (float)(skin.Weights[v * skin.Dimension + axis] / sum) : 0);
                used += 16;
                if (used + 16 > buffer.Length) { ct.ThrowIfCancellationRequested(); output.Write(buffer, 0, used); used = 0; }
            }
            if (used > 0) { ct.ThrowIfCancellationRequested(); output.Write(buffer, 0, used); }
        }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
    }

    private static bool IsSortedByIndex(ReadOnlySpan<MeshShapeVertex> vertices)
    {
        for (var i = 1; i < vertices.Length; i++)
            if (vertices[i].Index <= vertices[i - 1].Index) return false;
        return true;
    }

    private static Descriptor Morph(Stream output, ReadOnlySpan<MeshShapeVertex> vertices, int vertexCount, bool normals, CancellationToken ct)
    {
        Align(output); var start = output.Position;
        double[] min = [double.MaxValue, double.MaxValue, double.MaxValue],
            max = [double.MinValue, double.MinValue, double.MinValue];
        var index = 0;
        var buffer = ArrayPool<byte>.Shared.Rent(1 << 16);
        var used = 0;
        try
        {
            for (var v = 0; v < vertexCount; v++)
            {
                if ((v & 1023) == 0) ct.ThrowIfCancellationRequested();
                var value = Vector3.Zero;
                if (index < vertices.Length && vertices[index].Index == v)
                { value = normals ? vertices[index].Normal : vertices[index].Position; index++; }
                value.X = -value.X;
                var data = buffer.AsSpan(used, 12);
                for (var axis = 0; axis < 3; axis++)
                {
                    var f = value[axis];
                    if (!float.IsFinite(f)) throw new InvalidDataException("Morph delta is nonfinite.");
                    BinaryPrimitives.WriteSingleLittleEndian(data[(axis * 4)..], f == 0 ? 0 : f);
                    min[axis] = Math.Min(min[axis], f); max[axis] = Math.Max(max[axis], f);
                }
                used += 12;
                if (used + 12 > buffer.Length) { ct.ThrowIfCancellationRequested(); output.Write(buffer, 0, used); used = 0; }
            }
            if (used > 0) { ct.ThrowIfCancellationRequested(); output.Write(buffer, 0, used); }
        }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
        return new(start, output.Position - start, vertexCount, "VEC3", 5126, 34962, normals ? null : min, normals ? null : max);
    }

    private static void Align(Stream output)
    { while (output.Position % 4 != 0) output.WriteByte(0); }
    private sealed record Descriptor(long Offset, long Length, int Count, string Type, int ComponentType,
        int? Target, double[]? Min = null, double[]? Max = null);
}
