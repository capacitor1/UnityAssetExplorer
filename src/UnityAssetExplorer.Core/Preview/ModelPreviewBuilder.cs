using System.Buffers;
using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.InteropServices;
using StbImageSharp;
using UnityAssetExplorer.Core.Assets.Common;
using UnityAssetExplorer.Core.Assets.GameObject;
using UnityAssetExplorer.Core.Assets.Mesh;
using UnityAssetExplorer.Core.Diagnostics;
using UnityAssetExplorer.Core.IO;
using UnityAssetExplorer.Core.IO.Buffers;
using UnityAssetExplorer.Core.IO.Cache;
using UnityAssetExplorer.Core.Session;

namespace UnityAssetExplorer.Core.Preview;

/// <summary>
/// Converts Unity/GLB model data into upload-ready static preview buffers. Skinning and hierarchy
/// transforms run here, once, on the preview worker; the UI only creates GL buffers.
/// </summary>
public static class ModelPreviewBuilder
{
    public static ModelPreviewScene FromMesh(AssetEntry entry, IProgress<PreviewProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        cancellationToken.ThrowIfCancellationRequested();
        progress?.Report(new PreviewProgress("Reading mesh", 0.15));
        var mesh = MeshView.Read(entry, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        progress?.Report(new PreviewProgress("Preparing mesh preview", 0.45));
        var positions = MirrorPositions(mesh.Vertices, cancellationToken);
        var normals = mesh.Normals is null ? null : MirrorNormals(mesh.Normals, cancellationToken);
        var uvs = mesh.Uv0 is null ? null : FlipUvs(mesh.Uv0, mesh.Uv0Dimension, cancellationToken);
        if (normals is not null && normals.Length != positions.Length)
            throw new InvalidDataException(
                $"Mesh '{mesh.Name}' normal count does not match its vertex count.");
        if (uvs is not null && uvs.Length != (long)(positions.Length / 3) * 2)
            throw new InvalidDataException(
                $"Mesh '{mesh.Name}' UV count does not match its vertex count.");
        var primitives = new List<ModelPreviewPrimitive>(mesh.SubMeshes.Count);
        for (var i = 0; i < mesh.SubMeshes.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var subMesh = mesh.SubMeshes[i];
            // Lines/points are not triangle lists; the preview treats every primitive as triangles.
            if (subMesh.Topology is 3 or 4 or 5) continue;
            var indices = GltfGeometryBuilder.Indices(mesh, subMesh).ToArray();
            if (indices.Length == 0) continue;
            if (indices.Length % 3 != 0)
                throw new InvalidDataException(
                    $"Mesh '{mesh.Name}' submesh {i} is not a complete triangle list.");
            primitives.Add(new(indices, 0));
        }
        if (primitives.Count == 0) throw new EmptyAssetException($"Mesh '{mesh.Name}' has no renderable triangles.");
        var preview = new ModelPreviewMesh(mesh.Name, positions, normals, uvs, primitives);
        var (min, max) = Bounds(positions, cancellationToken);
        var nodes = new[] { new ModelPreviewNode(mesh.Name, -1, Matrix4x4.Identity) };
        progress?.Report(new PreviewProgress("Model ready", 1));
        return new(nodes, [preview], [DefaultMaterial()], min, max);
    }

    public static ModelPreviewScene FromScene(GltfScene scene, IProgress<PreviewProgress>? progress = null,
        TempCache? cache = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scene);
        cancellationToken.ThrowIfCancellationRequested();
        progress?.Report(new PreviewProgress("Reading hierarchy", 0.05));
        var (ordered, parents) = Flatten(scene, cancellationToken);
        var indices = new Dictionary<HierarchyNode, int>(ordered.Count, ReferenceEqualityComparer.Instance);
        for (var i = 0; i < ordered.Count; i++) indices.Add(ordered[i], i);

        var world = new Matrix4x4[ordered.Count];
        for (var i = 0; i < ordered.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var local = LocalMatrix(ordered[i].Transform);
            world[i] = parents[i] < 0 ? local : Matrix4x4.Multiply(local, world[parents[i]]);
        }

        progress?.Report(new PreviewProgress("Preparing geometry", 0.2));
        var materials = BuildMaterials(scene.Materials, cache, cancellationToken);
        var meshes = new List<ModelPreviewMesh>();
        var nodes = new List<ModelPreviewNode>(ordered.Count);
        var meshByNode = new int[ordered.Count];
        Array.Fill(meshByNode, -1);
        var geometryNodes = 0;
        for (var i = 0; i < ordered.Count; i++)
            if (scene.NodeMeshes.ContainsKey(ordered[i])) geometryNodes++;
        var done = 0;
        for (var i = 0; i < ordered.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var node = ordered[i];
            if (!scene.NodeMeshes.TryGetValue(node, out var gltfMesh))
            {
                nodes.Add(new(node.Name, parents[i], world[i]));
                continue;
            }

            var skin = scene.NodeSkins.TryGetValue(node, out var foundSkin) ? foundSkin : null;
            var previewMesh = BuildMesh(gltfMesh, skin, world[i], world, indices, cancellationToken);
            meshByNode[i] = meshes.Count;
            meshes.Add(previewMesh);
            nodes.Add(new(node.Name, parents[i], skin is null ? world[i] : Matrix4x4.Identity));
            done++;
            if (geometryNodes > 0)
                progress?.Report(new PreviewProgress("Preparing geometry",
                    0.2 + 0.7 * done / geometryNodes));
        }

        var allMin = new Vector3(float.MaxValue);
        var allMax = new Vector3(float.MinValue);
        var hasBounds = false;
        foreach (var mesh in meshes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (mesh.Positions.Length == 0) continue;
            var (min, max) = Bounds(mesh.Positions, cancellationToken);
            if (!hasBounds)
            {
                allMin = min;
                allMax = max;
                hasBounds = true;
            }
            else
            {
                allMin = Vector3.Min(allMin, min);
                allMax = Vector3.Max(allMax, max);
            }
        }
        if (!hasBounds)
        {
            allMin = Vector3.Zero;
            allMax = Vector3.Zero;
        }
        progress?.Report(new PreviewProgress("Model ready", 1));
        return new(nodes, meshes, materials, allMin, allMax);
    }

    private static (List<HierarchyNode> Ordered, int[] Parents) Flatten(GltfScene scene,
        CancellationToken cancellationToken)
    {
        var ordered = new List<HierarchyNode>();
        var parents = new List<int>();
        var seen = new HashSet<HierarchyNode>(ReferenceEqualityComparer.Instance);
        var stack = new Stack<(HierarchyNode Node, int Parent)>();
        for (var i = scene.ExtraRoots.Count - 1; i >= 0; i--) stack.Push((scene.ExtraRoots[i], -1));
        stack.Push((scene.Root, -1));
        while (stack.TryPop(out var item))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!seen.Add(item.Node))
                throw new InvalidDataException("Model hierarchy shares a node or contains a cycle.");
            var index = ordered.Count;
            ordered.Add(item.Node);
            parents.Add(item.Parent);
            for (var i = item.Node.Children.Count - 1; i >= 0; i--)
                stack.Push((item.Node.Children[i], index));
        }
        return (ordered, parents.ToArray());
    }

    private static Matrix4x4 LocalMatrix(TransformView? transform)
    {
        if (transform is null) return Matrix4x4.Identity;
        transform.ValidateGltfTransform();
        var p = transform.Position;
        var r = transform.Rotation;
        var s = transform.Scale;
        var inverse = 1 / Math.Sqrt((double)r.X * r.X + (double)r.Y * r.Y + (double)r.Z * r.Z + (double)r.W * r.W);
        var rotation = Quaternion.Normalize(new Quaternion(
            (float)(r.X * inverse), (float)(-r.Y * inverse), (float)(-r.Z * inverse), (float)(r.W * inverse)));
        return Matrix4x4.CreateScale(s.X, s.Y, s.Z) *
               Matrix4x4.CreateFromQuaternion(rotation) *
               Matrix4x4.CreateTranslation(-p.X, p.Y, p.Z);
    }

    private static List<ModelPreviewMaterial> BuildMaterials(IReadOnlyList<GltfMaterial> materials,
        TempCache? cache, CancellationToken cancellationToken)
    {
        var result = new List<ModelPreviewMaterial>(materials.Count);
        if (materials.Count == 0) { result.Add(DefaultMaterial()); return result; }
        // Materials commonly share the same texture object/path; decode each unique image only once.
        var bySource = new Dictionary<IRandomAccessSource, DecodedTexture>(
            ReferenceEqualityComparer.Instance);
        var byPath = new Dictionary<string, DecodedTexture>(StringComparer.OrdinalIgnoreCase);
        foreach (var material in materials)
        {
            cancellationToken.ThrowIfCancellationRequested();
            DecodedTexture? texture = null;
            if (material.BaseColorTexture is { } image)
            {
                texture = image.Source is { } source
                    ? GetCachedTexture(bySource, source, image, cache, cancellationToken)
                    : GetCachedTexture(byPath, image.Path, image, cache, cancellationToken);
            }
            result.Add(new(material.Name, material.BaseColorFactor, material.DoubleSided, material.AlphaMode,
                material.AlphaCutoff, texture?.Rgba, texture?.Width ?? 0, texture?.Height ?? 0,
                texture?.Source));
        }
        return result;
    }

    private static DecodedTexture GetCachedTexture<TKey>(
        Dictionary<TKey, DecodedTexture> cache, TKey key, GltfImage image, TempCache? storage,
        CancellationToken cancellationToken) where TKey : notnull
    {
        if (cache.TryGetValue(key, out var cached)) return cached;
        cached = DecodeTexture(image, storage, cancellationToken);
        cache.Add(key, cached);
        return cached;
    }

    private static DecodedTexture DecodeTexture(GltfImage image, TempCache? storage,
        CancellationToken cancellationToken)
    {
        try
        {
            var bytes = ReadImageBytes(image, cancellationToken);
            var decoded = ImageResult.FromMemory(bytes, ColorComponents.RedGreenBlueAlpha);
            if (storage is null) return new(null, decoded.Data, decoded.Width, decoded.Height);
            var key = storage.CreateKey("model-preview-texture");
            using (var writer = storage.CreateWriteStream(key, expectedLength: decoded.Data.Length,
                       cancellationToken: cancellationToken))
            {
                writer.Write(decoded.Data);
            }
            return new(storage.OpenSource(key), null, decoded.Width, decoded.Height);
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or InvalidDataException or
            NotSupportedException or InvalidOperationException)
        {
            // A broken preview texture is not a broken model; keep the material untextured.
            return default;
        }
    }

    private readonly record struct DecodedTexture(IRandomAccessSource? Source, byte[]? Rgba, int Width, int Height);

    private static byte[] ReadImageBytes(GltfImage image, CancellationToken cancellationToken)
    {
        if (image.Source is { } source) return ReadAllBytes(source, cancellationToken);
        using var file = FileSource.Open(image.Path);
        return ReadAllBytes(file, cancellationToken);
    }

    private static byte[] ReadAllBytes(IRandomAccessSource source, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (source.Length > Array.MaxLength)
            throw new InvalidDataException("Preview texture is too large for a managed byte array.");
        var data = new byte[ArrayCapacity.Length(source.Length)];
        var offset = 0;
        while (offset < data.Length)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var take = Math.Min(1 << 16, data.Length - offset);
            source.ReadExactly(offset, data.AsSpan(offset, take));
            offset += take;
        }
        return data;
    }

    private static ModelPreviewMesh BuildMesh(GltfMesh mesh, GltfSkin? skin, Matrix4x4 nodeWorld,
        Matrix4x4[] world, Dictionary<HierarchyNode, int> indices, CancellationToken cancellationToken)
    {
        var geometry = mesh.Geometry;
        var positions = geometry is not null && geometry.Attributes.TryGetValue("POSITION", out var pos)
            ? ReadFloats(pos, 3, cancellationToken)
            : MirrorPositions(mesh.Positions, cancellationToken);
        var normals = geometry is not null && geometry.Attributes.TryGetValue("NORMAL", out var norm)
            ? ReadFloats(norm, 3, cancellationToken)
            : mesh.Normals is null ? null : MirrorNormals(mesh.Normals, cancellationToken);
        var uvs = geometry is not null && geometry.Attributes.TryGetValue("TEXCOORD_0", out var uv)
            ? ReadFloats(uv, 2, cancellationToken)
            : mesh.Uvs is null ? null : FlipUvs(mesh.Uvs, mesh.UvDimension, cancellationToken);
        if (positions.Length % 3 != 0)
            throw new InvalidDataException("Preview positions are not XYZ triples.");
        if (normals is not null && normals.Length != positions.Length)
            throw new InvalidDataException("Preview normal count does not match its vertex count.");
        if (uvs is not null && uvs.Length != (long)(positions.Length / 3) * 2)
            throw new InvalidDataException("Preview UV count does not match its vertex count.");

        if (skin is not null)
        {
            if (geometry is null || !geometry.Attributes.TryGetValue("JOINTS_0", out var jointData) ||
                !geometry.Attributes.TryGetValue("WEIGHTS_0", out var weightData))
                throw new InvalidDataException("Skinned mesh has no JOINTS_0/WEIGHTS_0 data.");
            var joints = ReadUInts(jointData, 4, cancellationToken);
            var weights = ReadFloats(weightData, 4, cancellationToken);
            if (joints.Length != (long)(positions.Length / 3) * 4 || weights.Length != joints.Length)
                throw new InvalidDataException("Skin attribute counts do not match the vertex count.");
            if (skin.Joints.Count != skin.InverseBindMatrices.Count)
                throw new InvalidDataException("Skin joint and inverse-bind counts differ.");
            var bind = ReadFloats(skin.InverseBindMatrices, 16, cancellationToken);
            var jointsNode = new int[skin.Joints.Count];
            for (var i = 0; i < jointsNode.Length; i++)
                jointsNode[i] = indices.TryGetValue(skin.Joints[i], out var index) ? index : -1;
            var combined = new Matrix4x4[skin.Joints.Count];
            for (var i = 0; i < combined.Length; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (jointsNode[i] < 0) continue;
                var m = new Matrix4x4(bind[i * 16], bind[i * 16 + 1], bind[i * 16 + 2], bind[i * 16 + 3],
                    bind[i * 16 + 4], bind[i * 16 + 5], bind[i * 16 + 6], bind[i * 16 + 7],
                    bind[i * 16 + 8], bind[i * 16 + 9], bind[i * 16 + 10], bind[i * 16 + 11],
                    bind[i * 16 + 12], bind[i * 16 + 13], bind[i * 16 + 14], bind[i * 16 + 15]);
                combined[i] = Matrix4x4.Multiply(m, world[jointsNode[i]]);
            }
            var vertices = positions.Length / 3;
            // Positions/normals are always owned arrays here (read or mirrored), so skin in place
            // instead of allocating a second full vertex buffer.
            for (var v = 0; v < vertices; v++)
            {
                if ((v & 255) == 0) cancellationToken.ThrowIfCancellationRequested();
                var position = new Vector3(positions[v * 3], positions[v * 3 + 1], positions[v * 3 + 2]);
                var normal = normals is null ? Vector3.Zero : new Vector3(normals[v * 3], normals[v * 3 + 1], normals[v * 3 + 2]);
                var outPosition = Vector3.Zero;
                var outNormal = Vector3.Zero;
                var total = 0f;
                for (var axis = 0; axis < 4; axis++)
                {
                    var weight = weights[v * 4 + axis];
                    if (!(weight > 0) || !float.IsFinite(weight)) continue;
                    var joint = joints[v * 4 + axis];
                    if (joint >= combined.Length) throw new InvalidDataException("Skin joint index exceeds its table.");
                    var jointIndex = (int)joint;
                    if (jointsNode[jointIndex] < 0)
                        throw new InvalidDataException("Skin joint is not part of the preview hierarchy.");
                    var m = combined[jointIndex];
                    outPosition += Vector3.Transform(position, m) * weight;
                    if (normals is not null) outNormal += Vector3.TransformNormal(normal, m) * weight;
                    total += weight;
                }
                if (!(total > 0) || !float.IsFinite(total))
                {
                    outPosition = position;
                    outNormal = normal;
                }
                else
                {
                    var inverseTotal = 1 / total;
                    outPosition *= inverseTotal;
                    outNormal *= inverseTotal;
                }
                positions[v * 3] = outPosition.X;
                positions[v * 3 + 1] = outPosition.Y;
                positions[v * 3 + 2] = outPosition.Z;
                if (normals is not null)
                {
                    var normalized = outNormal.LengthSquared() > 0 ? Vector3.Normalize(outNormal) : normal;
                    normals[v * 3] = normalized.X;
                    normals[v * 3 + 1] = normalized.Y;
                    normals[v * 3 + 2] = normalized.Z;
                }
            }
        }
        else
        {
            var vertices = positions.Length / 3;
            for (var v = 0; v < vertices; v++)
            {
                if ((v & 255) == 0) cancellationToken.ThrowIfCancellationRequested();
                var p = Vector3.Transform(new Vector3(positions[v * 3], positions[v * 3 + 1], positions[v * 3 + 2]),
                    nodeWorld);
                positions[v * 3] = p.X;
                positions[v * 3 + 1] = p.Y;
                positions[v * 3 + 2] = p.Z;
                if (normals is not null)
                {
                    var n = Vector3.TransformNormal(new Vector3(normals[v * 3], normals[v * 3 + 1],
                        normals[v * 3 + 2]), nodeWorld);
                    n = n.LengthSquared() > 0 ? Vector3.Normalize(n) : -Vector3.UnitY;
                    normals[v * 3] = n.X;
                    normals[v * 3 + 1] = n.Y;
                    normals[v * 3 + 2] = n.Z;
                }
            }
        }

        var primitives = new List<ModelPreviewPrimitive>(mesh.Primitives.Count);
        foreach (var primitive in mesh.Primitives)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (primitive.Mode != 4) continue;
            var source = primitive.PreparedIndices is { } prepared
                ? ReadUInts(prepared, 1, cancellationToken)
                : primitive.Indices;
            if (source.Length == 0) continue;
            if (source.Length % 3 != 0) throw new InvalidDataException("Model primitive is not a complete triangle list.");
            var vertexCount = positions.Length / 3;
            for (var i = 0; i < source.Length; i++)
                if (source[i] >= vertexCount) throw new InvalidDataException("Model primitive index exceeds its vertex count.");
            primitives.Add(new(source, primitive.MaterialIndex));
        }
        return new(mesh.Name, positions, normals, uvs, primitives);
    }

    private static float[] ReadFloats(GltfAccessorData data, int components, CancellationToken cancellationToken)
    {
        if (data.ComponentType != 5126 || !string.Equals(data.Type, components switch
        { 1 => "SCALAR", 2 => "VEC2", 3 => "VEC3", 4 => "VEC4", 16 => "MAT4", _ => string.Empty }, StringComparison.Ordinal))
            throw new InvalidDataException("Preview accessor is not a supported float type.");
        var count = checked(data.Count * components);
        if (data.Source.Length != (long)count * 4)
            throw new InvalidDataException("Preview accessor length does not match its count/type.");
        var result = new float[count];
        using var stream = new SourceReadStream(data.Source, cancellationToken);
        var buffer = ArrayPool<byte>.Shared.Rent(1 << 16);
        try
        {
            var offset = 0;
            while (offset < result.Length)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var take = Math.Min(buffer.Length / 4, result.Length - offset);
                var bytes = buffer.AsSpan(0, take * 4);
                stream.ReadExactly(bytes);
                // Accessor bytes are stored little-endian; on LE hosts the float payload is a plain copy.
                if (BitConverter.IsLittleEndian)
                    MemoryMarshal.Cast<byte, float>(bytes).CopyTo(result.AsSpan(offset, take));
                else
                    for (var i = 0; i < take; i++)
                        result[offset + i] = BinaryPrimitives.ReadSingleLittleEndian(bytes.Slice(i * 4, 4));
                offset += take;
            }
        }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
        return result;
    }

    private static uint[] ReadUInts(GltfAccessorData data, int components, CancellationToken cancellationToken)
    {
        var scalar = components == 1;
        if (!scalar && !string.Equals(data.Type, components switch
        { 2 => "VEC2", 3 => "VEC3", 4 => "VEC4", _ => string.Empty }, StringComparison.Ordinal))
            throw new InvalidDataException("Preview index accessor has an unsupported type.");
        var count = checked(data.Count * components);
        var size = data.ComponentType switch { 5121 => 1, 5123 => 2, 5125 => 4, _ => 0 };
        if (size == 0 || data.Source.Length != (long)count * size)
            throw new InvalidDataException("Preview index accessor length does not match its count/type.");
        var result = new uint[count];
        using var stream = new SourceReadStream(data.Source, cancellationToken);
        var buffer = ArrayPool<byte>.Shared.Rent(1 << 16);
        try
        {
            var offset = 0;
            while (offset < result.Length)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var take = Math.Min(buffer.Length / size, result.Length - offset);
                var bytes = buffer.AsSpan(0, take * size);
                stream.ReadExactly(bytes);
                if (BitConverter.IsLittleEndian && size == 4)
                {
                    MemoryMarshal.Cast<byte, uint>(bytes).CopyTo(result.AsSpan(offset, take));
                }
                else
                {
                    for (var i = 0; i < take; i++)
                    {
                        var at = i * size;
                        result[offset + i] = size switch
                        {
                            1 => bytes[at],
                            2 => BinaryPrimitives.ReadUInt16LittleEndian(bytes.Slice(at, 2)),
                            _ => BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(at, 4)),
                        };
                    }
                }
                offset += take;
            }
        }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
        return result;
    }

    private static float[] MirrorPositions(float[] values, CancellationToken cancellationToken)
    {
        if (values.Length % 3 != 0)
            throw new InvalidDataException("Preview positions are not XYZ triples.");
        var result = new float[values.Length];
        for (var i = 0; i < values.Length; i += 3)
        {
            if ((i & 0x3FFF) == 0) cancellationToken.ThrowIfCancellationRequested();
            result[i] = -values[i];
            result[i + 1] = values[i + 1];
            result[i + 2] = values[i + 2];
        }
        return result;
    }

    private static float[] MirrorNormals(float[] values, CancellationToken cancellationToken)
    {
        if (values.Length % 3 != 0)
            throw new InvalidDataException("Preview normals are not XYZ triples.");
        var result = new float[values.Length];
        for (var i = 0; i < values.Length; i += 3)
        {
            if ((i & 0x3FFF) == 0) cancellationToken.ThrowIfCancellationRequested();
            var x = -values[i];
            var y = values[i + 1];
            var z = values[i + 2];
            var length = Math.Sqrt((double)x * x + (double)y * y + (double)z * z);
            if (!(length > 0) || !double.IsFinite(length)) throw new InvalidDataException("Mesh normal is zero/nonfinite.");
            result[i] = (float)(x / length);
            result[i + 1] = (float)(y / length);
            result[i + 2] = (float)(z / length);
        }
        return result;
    }

    /// <summary>Normalizes any UV channel to the XY pair contract and flips V into texture space.</summary>
    private static float[] FlipUvs(float[] values, int dimension, CancellationToken cancellationToken)
    {
        if (dimension <= 0)
            throw new InvalidDataException("Preview UV channel has no dimension.");
        if (values.Length % dimension != 0)
            throw new InvalidDataException("Preview UV channel length does not match its dimension.");
        var vertices = values.Length / dimension;
        var result = new float[ArrayCapacity.Length((long)vertices * 2)];
        for (var v = 0; v < vertices; v++)
        {
            if ((v & 0x3FFF) == 0) cancellationToken.ThrowIfCancellationRequested();
            var at = v * dimension;
            result[v * 2] = values[at];
            result[v * 2 + 1] = dimension > 1 ? 1 - values[at + 1] : 0;
        }
        return result;
    }

    private static (Vector3 Min, Vector3 Max) Bounds(float[] positions, CancellationToken cancellationToken)
    {
        if (positions.Length % 3 != 0)
            throw new InvalidDataException("Preview positions are not XYZ triples.");
        var min = new Vector3(float.MaxValue);
        var max = new Vector3(float.MinValue);
        for (var i = 0; i < positions.Length; i += 3)
        {
            if ((i & 0x3FFF) == 0) cancellationToken.ThrowIfCancellationRequested();
            min = Vector3.Min(min, new Vector3(positions[i], positions[i + 1], positions[i + 2]));
            max = Vector3.Max(max, new Vector3(positions[i], positions[i + 1], positions[i + 2]));
        }
        if (positions.Length == 0) return (Vector3.Zero, Vector3.Zero);
        return (min, max);
    }

    private static ModelPreviewMaterial DefaultMaterial() =>
        new("Default", [1, 1, 1, 1], false, "OPAQUE", 0.5f, null, 0, 0);
}
