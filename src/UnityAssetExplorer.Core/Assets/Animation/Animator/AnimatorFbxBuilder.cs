using System.Buffers.Binary;
using System.Numerics;
using UnityAssetExplorer.Core.Assets.GameObject;
using UnityAssetExplorer.Core.Export;
using UnityAssetExplorer.Core.IO;
using UnityAssetExplorer.Core.IO.Buffers;

namespace UnityAssetExplorer.Core.Assets.Animation.Animator;

/// <summary>
/// Converts the already prepared glTF scene into binary-FBX input. The conversion uses the same
/// AnimeStudio coordinate convention (X-mirrored positions and (x,-y,-z,w) rotations), so FBX and
/// GLB describe the same model without a second Unity parse.
/// </summary>
public static class AnimatorFbxBuilder
{
    public static FbxExportModel Build(GltfScene scene, Func<GltfImage, string> publishTexture,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scene);
        ArgumentNullException.ThrowIfNull(publishTexture);
        cancellationToken.ThrowIfCancellationRequested();

        var (ordered, parents) = Flatten(scene, cancellationToken);
        var nodeIndices = new Dictionary<HierarchyNode, int>(ordered.Count, ReferenceEqualityComparer.Instance);
        for (var i = 0; i < ordered.Count; i++) nodeIndices.Add(ordered[i], i);

        var meshIndices = new Dictionary<GltfMesh, int>(ReferenceEqualityComparer.Instance);
        var meshes = new List<FbxExportMesh>();
        var skinIndices = new Dictionary<GltfSkin, int>(ReferenceEqualityComparer.Instance);
        var skins = new List<FbxExportSkin>();
        var model = new FbxExportModel([], [], [], [], []);
        try
        {
            var nodes = new List<FbxExportNode>(ordered.Count);
            for (var i = 0; i < ordered.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var node = ordered[i];
                var (px, py, pz, rx, ry, rz, rw, sx, sy, sz) = LocalTrs(node.Transform);
                var mesh = scene.NodeMeshes.TryGetValue(node, out var foundMesh)
                    ? GetMeshIndex(foundMesh) : -1;
                var skin = scene.NodeSkins.TryGetValue(node, out var foundSkin)
                    ? GetSkinIndex(foundSkin) : -1;
                nodes.Add(new(node.Name, parents[i], px, py, pz, rx, ry, rz, rw, sx, sy, sz, mesh, skin));
            }

            var materials = new List<FbxExportMaterial>(scene.Materials.Count);
            foreach (var material in scene.Materials)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var texture = material.BaseColorTexture is { } image ? publishTexture(image) : null;
                materials.Add(new(material.Name, material.BaseColorFactor, texture));
            }

            var animations = new List<FbxExportAnimation>(scene.Animations.Count);
            foreach (var animation in scene.Animations)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var channels = new List<FbxExportAnimationChannel>(animation.Channels.Count);
                foreach (var channel in animation.Channels)
                {
                    if (!nodeIndices.TryGetValue(channel.Node, out var nodeIndex)) continue;
                    channels.Add(new(nodeIndex, channel.Path, channel.Times, channel.Values, channel.Interpolation));
                }
                if (channels.Count > 0) animations.Add(new(animation.Name, channels));
            }

            var result = new FbxExportModel(nodes, meshes, materials, skins, animations);
            // Transfer ownership of any in-memory accessors created for direct GltfMesh arrays.
            result.TakeOwnershipFrom(model);
            return result;
        }
        catch
        {
            model.Dispose();
            throw;
        }

        int GetMeshIndex(GltfMesh mesh)
        {
            if (meshIndices.TryGetValue(mesh, out var found)) return found;
            var index = meshes.Count;
            meshIndices.Add(mesh, index);
            meshes.Add(CreateMesh(mesh, model, cancellationToken));
            return index;
        }

        int GetSkinIndex(GltfSkin skin)
        {
            if (skinIndices.TryGetValue(skin, out var found)) return found;
            var index = skins.Count;
            skinIndices.Add(skin, index);
            if (skin.Joints.Count != skin.InverseBindMatrices.Count)
                throw new InvalidDataException("FBX skin joint and inverse-bind counts differ.");
            var joints = new int[skin.Joints.Count];
            for (var i = 0; i < joints.Length; i++)
            {
                if (!nodeIndices.TryGetValue(skin.Joints[i], out var node)) 
                    throw new InvalidDataException("FBX skin joint is outside the exported node tree.");
                joints[i] = node;
            }
            skins.Add(new(joints, skin.InverseBindMatrices));
            return index;
        }
    }

    private static FbxExportMesh CreateMesh(GltfMesh mesh, FbxExportModel owner, CancellationToken ct)
    {
        if (mesh.Geometry is { } geometry)
        {
            if (!geometry.Attributes.TryGetValue("POSITION", out var positions))
                throw new InvalidDataException("FBX mesh has no position attribute.");
            geometry.Attributes.TryGetValue("NORMAL", out var normals);
            geometry.Attributes.TryGetValue("TEXCOORD_0", out var uvs);
            geometry.Attributes.TryGetValue("JOINTS_0", out var joints);
            geometry.Attributes.TryGetValue("WEIGHTS_0", out var weights);
            var primitives = new List<FbxExportPrimitive>(mesh.Primitives.Count);
            foreach (var primitive in mesh.Primitives)
            {
                ct.ThrowIfCancellationRequested();
                if (primitive.PreparedIndices is not { } indices)
                    throw new InvalidDataException("Prepared FBX mesh primitive has no index accessor.");
                primitives.Add(new(indices, primitive.MaterialIndex));
            }
            return new(mesh.Name, positions, normals, uvs, joints, weights, primitives);
        }

        var source = FloatSource(mesh.Positions, 3, mirrorX: true, cancellationToken: ct);
        owner.Own(source);
        var normalsAccessor = mesh.Normals is null ? null :
            FloatSource(mesh.Normals, 3, mirrorX: true, normalize: true, cancellationToken: ct);
        if (normalsAccessor is not null) owner.Own(normalsAccessor);
        var uvAccessor = mesh.Uvs is null ? null :
            FloatSource(mesh.Uvs, mesh.UvDimension, flipV: true, cancellationToken: ct);
        if (uvAccessor is not null) owner.Own(uvAccessor);
        var primitives2 = new List<FbxExportPrimitive>(mesh.Primitives.Count);
        foreach (var primitive in mesh.Primitives)
        {
            ct.ThrowIfCancellationRequested();
            var indices = UIntSource(primitive.Indices);
            owner.Own(indices);
            var count = primitive.Indices.Length;
            primitives2.Add(new(new(indices, count, "SCALAR", 5125), primitive.MaterialIndex));
        }
        return new(mesh.Name, new(source, mesh.Positions.Length / 3, "VEC3", 5126),
            normalsAccessor is null ? null : new(normalsAccessor, mesh.Normals!.Length / 3, "VEC3", 5126),
            uvAccessor is null ? null : new(uvAccessor, mesh.Uvs!.Length / mesh.UvDimension, "VEC2", 5126),
            null, null, primitives2);
    }

    private static MemorySource FloatSource(float[] values, int dimension, bool mirrorX = false,
        bool flipV = false, bool normalize = false, CancellationToken cancellationToken = default)
    {
        var data = new byte[values.Length * 4];
        // The caller's vertex arrays are shared scene data; never transform them in place.
        Span<float> element = stackalloc float[4];
        for (var i = 0; i < values.Length; i += dimension)
        {
            cancellationToken.ThrowIfCancellationRequested();
            for (var axis = 0; axis < dimension && axis < element.Length; axis++)
                element[axis] = values[i + axis];
            if (mirrorX) element[0] = -element[0];
            if (dimension > 1 && flipV) element[1] = 1 - element[1];
            if (normalize)
            {
                var x = element[0];
                var y = element[1];
                var z = element[2];
                var length = Math.Sqrt((double)x * x + (double)y * y + (double)z * z);
                if (!(length > 0) || !double.IsFinite(length)) throw new InvalidDataException("FBX normal is zero/nonfinite.");
                element[0] = (float)(x / length);
                element[1] = (float)(y / length);
                element[2] = (float)(z / length);
            }
            for (var axis = 0; axis < dimension; axis++)
                BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan((i + axis) * 4, 4), element[axis]);
        }
        return new(data, data.Length, "fbx-array");
    }

    private static MemorySource UIntSource(uint[] values)
    {
        var data = new byte[values.Length * 4];
        for (var i = 0; i < values.Length; i++)
            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(i * 4, 4), values[i]);
        return new(data, data.Length, "fbx-indices");
    }

    private static (float Px, float Py, float Pz, float Rx, float Ry, float Rz, float Rw,
        float Sx, float Sy, float Sz) LocalTrs(TransformView? transform)
    {
        if (transform is null) return (0, 0, 0, 0, 0, 0, 1, 1, 1, 1);
        transform.ValidateGltfTransform();
        var p = transform.Position;
        var r = transform.Rotation;
        var s = transform.Scale;
        var inverse = 1 / Math.Sqrt((double)r.X * r.X + (double)r.Y * r.Y + (double)r.Z * r.Z + (double)r.W * r.W);
        return (-p.X, p.Y, p.Z, (float)(r.X * inverse), (float)(-r.Y * inverse),
            (float)(-r.Z * inverse), (float)(r.W * inverse), s.X, s.Y, s.Z);
    }

    private static (List<HierarchyNode> Ordered, int[] Parents) Flatten(GltfScene scene, CancellationToken ct)
    {
        var ordered = new List<HierarchyNode>();
        var parents = new List<int>();
        var seen = new HashSet<HierarchyNode>(ReferenceEqualityComparer.Instance);
        var stack = new Stack<(HierarchyNode Node, int Parent)>();
        for (var i = scene.ExtraRoots.Count - 1; i >= 0; i--) stack.Push((scene.ExtraRoots[i], -1));
        stack.Push((scene.Root, -1));
        while (stack.TryPop(out var item))
        {
            ct.ThrowIfCancellationRequested();
            if (!seen.Add(item.Node)) throw new InvalidDataException("FBX hierarchy shares a node or contains a cycle.");
            var index = ordered.Count;
            ordered.Add(item.Node);
            parents.Add(item.Parent);
            for (var i = item.Node.Children.Count - 1; i >= 0; i--)
                stack.Push((item.Node.Children[i], index));
        }
        return (ordered, parents.ToArray());
    }
}
