using UnityAssetExplorer.Core.Assets.Common;
using UnityAssetExplorer.Core.IO.Buffers;

namespace UnityAssetExplorer.Core.Assets.Mesh;

public sealed partial class MeshView
{
    private sealed record CompressedData(PackedFloatVector Vertices, PackedFloatVector Uv,
        PackedFloatVector? BindPoses, PackedFloatVector Normals, PackedIntVector NormalSigns,
        PackedIntVector Weights, PackedIntVector Bones, PackedIntVector Triangles, uint UvInfo)
    {
        public bool HasGeometry => Vertices.NumItems != 0 || Uv.NumItems != 0 || Normals.NumItems != 0 || Triangles.NumItems != 0;

        public static CompressedData Read(SourceCursor cursor, UnityVersion version)
        {
            var positions = PackedFloatVector.Read(ref cursor);
            var uv = PackedFloatVector.Read(ref cursor);
            var poses = version.AtLeast(5) ? null : PackedFloatVector.Read(ref cursor);
            var normals = PackedFloatVector.Read(ref cursor);
            _ = PackedFloatVector.Read(ref cursor); // tangents
            var weights = PackedIntVector.Read(ref cursor);
            var signs = PackedIntVector.Read(ref cursor);
            _ = PackedIntVector.Read(ref cursor); // tangent signs
            if (version.AtLeast(5)) _ = PackedFloatVector.Read(ref cursor); // colors
            var bones = PackedIntVector.Read(ref cursor);
            var triangles = PackedIntVector.Read(ref cursor);
            uint uvInfo = 0;
            if (version.AtLeast(3, 5))
            {
                if (version.AtLeast(5)) uvInfo = cursor.ReadUInt32();
                else _ = PackedIntVector.Read(ref cursor); // legacy colors
            }
            return new(positions, uv, poses, normals, signs, weights, bones, triangles, uvInfo);
        }
    }

    private static float[] UnpackNormals(PackedFloatVector vector, PackedIntVector signs, int vertexCount, CancellationToken ct)
    {
        if (vector.NumItems != (long)vertexCount * 2 || signs.NumItems != vertexCount)
            throw new InvalidDataException("Compressed normals/signs do not match the vertex count.");
        var xy = vector.UnpackFloats(2, 8, cancellationToken: ct);
        var signValues = signs.UnpackUnsigned(ct);
        var normals = new float[ArrayCapacity.Length((long)vertexCount * 3)];
        for (var i = 0; i < vertexCount; i++)
        {
            if ((i & 1023) == 0) ct.ThrowIfCancellationRequested();
            if (signValues[i] > 1) throw new InvalidDataException("Compressed normal sign is not a bit.");
            var x = xy[i * 2]; var y = xy[i * 2 + 1];
            var zSquared = 1 - x * x - y * y;
            var z = zSquared >= 0 ? MathF.Sqrt(zSquared) : 0;
            if (zSquared < 0)
            {
                var length = MathF.Sqrt(x * x + y * y);
                x /= length; y /= length;
            }
            if (signValues[i] == 0) z = -z;
            normals[i * 3] = x; normals[i * 3 + 1] = y; normals[i * 3 + 2] = z;
        }
        return normals;
    }

    private static float[]? UnpackUv0(PackedFloatVector vector, uint uvInfo, int vertexCount,
        out int dimension, CancellationToken ct)
    {
        if (uvInfo == 0)
        {
            dimension = 2;
            if (vector.NumItems != (long)vertexCount * 2 && vector.NumItems != (long)vertexCount * 4)
                throw new InvalidDataException("Legacy compressed UV count does not match UV0/UV1.");
            return vector.UnpackFloats(2, 8, 0, vertexCount, ct);
        }
        var componentCount = 0;
        for (var channel = 0; channel < 8; channel++)
        {
            var bits = (uvInfo >> (channel * 4)) & 15;
            if ((bits & 4) != 0) componentCount += 1 + (int)(bits & 3);
        }
        if ((long)componentCount * vertexCount != vector.NumItems)
            throw new InvalidDataException("Compressed UVInfo does not describe its UV payload.");
        var first = uvInfo & 15;
        dimension = (first & 4) == 0 ? 0 : 1 + (int)(first & 3);
        return dimension == 0 ? null : vector.UnpackFloats(dimension, dimension * 4, 0, vertexCount, ct);
    }

    private static MeshSkinData UnpackSkin(PackedIntVector vector, PackedIntVector boneVector, int vertexCount, CancellationToken ct)
    {
        var packedWeights = vector.UnpackUnsigned(ct);
        var packedBones = boneVector.UnpackUnsigned(ct);
        var weights = new float[ArrayCapacity.Length((long)vertexCount * 4)];
        var bones = new uint[weights.Length];
        var vertex = 0; var component = 0; var sum = 0; var boneOffset = 0;
        foreach (var weight in packedWeights)
        {
            if ((boneOffset & 1023) == 0) ct.ThrowIfCancellationRequested();
            if (vertex >= vertexCount || weight > 31 || sum + weight > 31 || boneOffset >= packedBones.Length)
                throw new InvalidDataException("Compressed skin has an invalid weight/bone count.");
            weights[vertex * 4 + component] = weight / 31f;
            bones[vertex * 4 + component++] = packedBones[boneOffset++];
            sum += (int)weight;
            if (sum == 31) { vertex++; component = 0; sum = 0; }
            else if (component == 3)
            {
                if (boneOffset >= packedBones.Length) throw new InvalidDataException("Compressed skin is missing its fourth bone.");
                weights[vertex * 4 + 3] = (31 - sum) / 31f;
                bones[vertex * 4 + 3] = packedBones[boneOffset++];
                vertex++; component = 0; sum = 0;
            }
        }
        if (vertex != vertexCount || component != 0 || boneOffset != packedBones.Length)
            throw new InvalidDataException("Compressed skin does not match its vertices/bones.");
        return new(weights, bones, 4);
    }
}
