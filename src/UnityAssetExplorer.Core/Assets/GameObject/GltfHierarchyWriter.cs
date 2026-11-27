using System.Buffers.Binary;
using System.Globalization;
using System.Text.Json;
using UnityAssetExplorer.Core.IO;

namespace UnityAssetExplorer.Core.Assets.GameObject;

/// <summary>Streaming GLB writer. Only indices/descriptor metadata are retained; BIN uses borrowed sources.</summary>
public static partial class GltfHierarchyWriter
{
    public static void Write(string path, HierarchyNode root, CancellationToken cancellationToken = default)
        => Write(path, new GltfScene(root, [], new Dictionary<HierarchyNode, GltfMesh>(ReferenceEqualityComparer.Instance), []), cancellationToken);
    public static void Write(Stream output, HierarchyNode root, CancellationToken cancellationToken = default)
        => Write(output, new GltfScene(root, [], new Dictionary<HierarchyNode, GltfMesh>(ReferenceEqualityComparer.Instance), []), cancellationToken);
    public static void Write(string path, GltfScene scene, CancellationToken cancellationToken = default)
        => Write(path, scene, GltfWriteOptions.Embedded, cancellationToken);
    public static void Write(Stream output, GltfScene scene, CancellationToken cancellationToken = default)
        => Write(output, scene, GltfWriteOptions.Embedded, cancellationToken);
    public static void Write(string path, GltfScene scene, GltfWriteOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(options);
        cancellationToken.ThrowIfCancellationRequested();
        using var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16);
        Write(stream, scene, options, cancellationToken);
    }
    public static void Write(Stream output, GltfScene scene, GltfWriteOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(output); ArgumentNullException.ThrowIfNull(scene); ArgumentNullException.ThrowIfNull(options);
        if (!output.CanSeek || !output.CanWrite) throw new ArgumentException("GLB output must be writable and seekable.", nameof(output));
        var nodes = Flatten(scene, cancellationToken);
        var indices = new Dictionary<HierarchyNode, int>(nodes.Count, ReferenceEqualityComparer.Instance);
        for (var i = 0; i < nodes.Count; i++) indices.Add(nodes[i], i);
        var meshes = new Dictionary<GltfMesh, int>(ReferenceEqualityComparer.Instance);
        for (var i = 0; i < scene.Meshes.Count; i++) meshes.Add(scene.Meshes[i], i);
        var skins = new Dictionary<GltfSkin, int>(ReferenceEqualityComparer.Instance);
        for (var i = 0; i < scene.Skins.Count; i++) skins.Add(scene.Skins[i], i);
        var layout = new GltfBinaryLayout(scene, options, cancellationToken);
        var start = output.Position;
        Span<byte> header = stackalloc byte[20];
        Header(header, 0, 0); output.Write(header);
        long jsonLength;
        using (var writer = new Utf8JsonWriter(output))
        {
            writer.WriteStartObject(); writer.WriteStartObject("asset");
            writer.WriteString("version", "2.0"); writer.WriteString("generator", "UnityAssetExplorer"); writer.WriteEndObject();
            writer.WriteNumber("scene", 0); writer.WriteStartArray("scenes"); writer.WriteStartObject();
            if (!string.IsNullOrWhiteSpace(scene.Root.Name)) JsonStreamWriter.WriteString(writer, "name", scene.Root.Name, cancellationToken);
            writer.WriteStartArray("nodes"); writer.WriteNumberValue(0);
            foreach (var extraRoot in scene.ExtraRoots) writer.WriteNumberValue(indices[extraRoot]);
            writer.WriteEndArray(); writer.WriteEndObject(); writer.WriteEndArray();
            writer.WriteStartArray("nodes");
            foreach (var node in nodes)
            {
                cancellationToken.ThrowIfCancellationRequested();
                WriteNode(writer, node, scene, indices, meshes, skins, cancellationToken);
                writer.Flush(); ValidateGlbLength(checked(writer.BytesCommitted + 20));
            }
            writer.WriteEndArray();
            WriteMeshes(writer, scene, layout, cancellationToken);
            WriteMaterials(writer, scene, layout, cancellationToken);
            WriteSkins(writer, scene, layout, indices, cancellationToken);
            WriteAnimations(writer, scene, layout, indices, cancellationToken);
            WriteClipAttachments(writer, scene, layout, indices, cancellationToken);
            WriteBinaryMetadata(writer, layout, cancellationToken);
            writer.WriteEndObject(); writer.Flush(); jsonLength = writer.BytesCommitted;
        }
        var paddedJson = checked((jsonLength + 3) & ~3L);
        var paddedBin = checked((layout.ByteLength + 3) & ~3L);
        var total = checked(20 + paddedJson + (layout.Views.Count > 0 ? 8 + paddedBin : 0));
        ValidateGlbLength(total);
        cancellationToken.ThrowIfCancellationRequested();
        Span<byte> padding = stackalloc byte[3]; padding.Fill((byte)' ');
        output.Write(padding[..(int)(paddedJson - jsonLength)]);
        if (layout.Views.Count > 0)
        {
            Span<byte> chunk = stackalloc byte[8];
            BinaryPrimitives.WriteUInt32LittleEndian(chunk, checked((uint)paddedBin));
            BinaryPrimitives.WriteUInt32LittleEndian(chunk[4..], 0x004E4942); output.Write(chunk);
            layout.WriteBinary(output, cancellationToken);
            padding.Clear(); output.Write(padding[..(int)(paddedBin - layout.ByteLength)]);
        }
        var end = output.Position;
        if (end - start != total) throw new InvalidDataException("GLB data did not match its planned length.");
        Header(header, checked((uint)total), checked((uint)paddedJson));
        output.Position = start; output.Write(header); output.Position = end;
    }

    private static List<HierarchyNode> Flatten(GltfScene scene, CancellationToken ct)
    {
        var root = scene.Root;
        ArgumentNullException.ThrowIfNull(root);
        var nodes = new List<HierarchyNode>();
        var seen = new HashSet<HierarchyNode>(ReferenceEqualityComparer.Instance);
        var stack = new Stack<HierarchyNode>();
        for (var i = scene.ExtraRoots.Count - 1; i >= 0; i--) stack.Push(scene.ExtraRoots[i]);
        stack.Push(root);
        while (stack.TryPop(out var node))
        {
            ct.ThrowIfCancellationRequested();
            if (!seen.Add(node)) throw new InvalidDataException("GLB hierarchy contains a cycle or shared child.");
            node.Transform?.ValidateGltfTransform(); nodes.Add(node);
            for (var i = node.Children.Count - 1; i >= 0; i--) stack.Push(node.Children[i]);
        }
        return nodes;
    }

    private static void WriteNode(Utf8JsonWriter w, HierarchyNode node, GltfScene scene,
        Dictionary<HierarchyNode, int> nodes, Dictionary<GltfMesh, int> meshes,
        Dictionary<GltfSkin, int> skins, CancellationToken ct)
    {
        w.WriteStartObject(); JsonStreamWriter.WriteString(w, "name", string.IsNullOrWhiteSpace(node.Name) ?
            "GameObject_" + node.PathId.ToString(CultureInfo.InvariantCulture) : node.Name, ct);
        if (node.Transform is { } t)
        {
            if (t.Position != (0f, 0f, 0f)) Vector(w, "translation", [-t.Position.X, t.Position.Y, t.Position.Z]);
            var r = t.Rotation;
            var inverse = 1 / Math.Sqrt((double)r.X * r.X + (double)r.Y * r.Y + (double)r.Z * r.Z + (double)r.W * r.W);
            var x = (float)(r.X * inverse); var y = (float)(-r.Y * inverse);
            var z = (float)(-r.Z * inverse); var q = (float)(r.W * inverse);
            if (x != 0 || y != 0 || z != 0 || (q != 1 && q != -1)) Vector(w, "rotation", [x, y, z, q]);
            if (t.Scale != (1f, 1f, 1f)) Vector(w, "scale", [t.Scale.X, t.Scale.Y, t.Scale.Z]);
        }
        if (scene.NodeMeshes.TryGetValue(node, out var mesh)) w.WriteNumber("mesh", meshes[mesh]);
        if (scene.NodeSkins.TryGetValue(node, out var skin)) w.WriteNumber("skin", skins[skin]);
        if (scene.NodeWeights.TryGetValue(node, out var weights)) Vector(w, "weights", weights);
        if (scene.MeshAttachments.TryGetValue(node, out var attachment))
        { w.WriteStartObject("extras"); w.WriteNumber("unitySkinnedMeshNode", nodes[attachment]); w.WriteEndObject(); }
        if (node.Children.Count > 0)
        { w.WriteStartArray("children"); foreach (var child in node.Children) w.WriteNumberValue(nodes[child]); w.WriteEndArray(); }
        w.WriteEndObject();
    }

    private static void Vector(Utf8JsonWriter w, string name, ReadOnlySpan<float> values)
    { w.WriteStartArray(name); foreach (var value in values) w.WriteNumberValue(value == 0 ? 0 : value); w.WriteEndArray(); }
    internal static void ValidateGlbLength(long bytes)
    {
        if (bytes < 20 || bytes > uint.MaxValue)
            throw new InvalidDataException($"GLB length {bytes} cannot be represented by its UInt32 format header.");
    }
    private static void Header(Span<byte> h, uint total, uint json)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(h, 0x46546C67); BinaryPrimitives.WriteUInt32LittleEndian(h[4..], 2);
        BinaryPrimitives.WriteUInt32LittleEndian(h[8..], total); BinaryPrimitives.WriteUInt32LittleEndian(h[12..], json);
        BinaryPrimitives.WriteUInt32LittleEndian(h[16..], 0x4E4F534A);
    }
}
