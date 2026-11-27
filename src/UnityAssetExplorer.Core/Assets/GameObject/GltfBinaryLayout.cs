using UnityAssetExplorer.Core.Export;
using UnityAssetExplorer.Core.IO;

namespace UnityAssetExplorer.Core.Assets.GameObject;

internal sealed record GltfView(long Offset, long Length, int? Target, Action<Stream, CancellationToken> Write);
internal sealed record GltfAccessor(int View, int Count, string Type, int Component, double[]? Min, double[]? Max);
internal sealed record GltfMeshLayout(Dictionary<string, int> Attributes, int[] Indices, Dictionary<string, int>[] Targets);

/// <summary>Small immutable metadata plus streaming callbacks. Shared data is deduplicated by identity.</summary>
internal sealed class GltfBinaryLayout
{
    public List<GltfView> Views { get; } = [];
    public List<GltfAccessor> Accessors { get; } = [];
    public Dictionary<GltfMesh, GltfMeshLayout> Meshes { get; } = new(ReferenceEqualityComparer.Instance);
    public Dictionary<GltfAccessorData, int> DataAccessors { get; } = new(ReferenceEqualityComparer.Instance);
    public Dictionary<GltfImage, int> ImageIndices { get; } = new(ReferenceEqualityComparer.Instance);
    public Dictionary<GltfImage, int> ImageViews { get; } = new(ReferenceEqualityComparer.Instance);
    public Dictionary<GltfImage, string> ImageUris { get; } = new(ReferenceEqualityComparer.Instance);
    public Dictionary<IRandomAccessSource, int> BlobViews { get; } = new(ReferenceEqualityComparer.Instance);
    public List<GltfImage> Images { get; } = [];
    public long ByteLength { get; private set; }
    private readonly Dictionary<(object, string, int), int> _arrays = [];
    private readonly GltfWriteOptions _options;

    public GltfBinaryLayout(GltfScene scene, GltfWriteOptions options, CancellationToken ct)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        if (!Enum.IsDefined(options.TextureStorage))
            throw new ArgumentOutOfRangeException(nameof(options), options.TextureStorage, "Unknown model texture storage.");
        if (options.TextureStorage == ModelTextureStorage.External && options.ExternalImageUri is null)
            throw new ArgumentException("External model texture storage requires an image URI writer.", nameof(options));

        var skinnedMeshes = new HashSet<GltfMesh>(ReferenceEqualityComparer.Instance);
        foreach (var node in scene.NodeSkins.Keys)
            if (scene.NodeMeshes.TryGetValue(node, out var mesh)) skinnedMeshes.Add(mesh);
        foreach (var mesh in scene.Meshes)
        {
            ct.ThrowIfCancellationRequested();
            var attributes = new Dictionary<string, int>(StringComparer.Ordinal);
            var targets = new List<Dictionary<string, int>>();
            if (mesh.Geometry is { } geometry)
            {
                foreach (var (name, data) in geometry.Attributes)
                {
                    if (!skinnedMeshes.Contains(mesh) && (name.StartsWith("JOINTS_", StringComparison.Ordinal) ||
                        name.StartsWith("WEIGHTS_", StringComparison.Ordinal))) continue;
                    attributes.Add(name, Data(data));
                }
                foreach (var target in geometry.Targets)
                    targets.Add(target.Attributes.ToDictionary(static p => p.Key, p => Data(p.Value), StringComparer.Ordinal));
            }
            else
            {
                if (mesh.Positions.Length == 0 || mesh.Positions.Length % 3 != 0)
                    throw new InvalidDataException("Mesh position array has invalid dimensions.");
                var count = mesh.Positions.Length / 3;
                attributes.Add("POSITION", Floats(mesh.Positions, 3, 3, count, "VEC3", GltfFloatConversion.MirrorX, true));
                if (mesh.Normals is { } normals)
                {
                    if (normals.Length != mesh.Positions.Length) throw new InvalidDataException("Normal/position counts differ.");
                    attributes.Add("NORMAL", Floats(normals, 3, 3, count, "VEC3", GltfFloatConversion.Normal, false));
                }
                if (mesh.Uvs is { } uv)
                    attributes.Add("TEXCOORD_0", Floats(uv, mesh.UvDimension, 2, count, "VEC2", GltfFloatConversion.Uv, false));
            }
            var indices = new int[mesh.Primitives.Count];
            if (indices.Length == 0) throw new InvalidDataException("glTF mesh contains no primitives.");
            for (var i = 0; i < indices.Length; i++)
            {
                var primitive = mesh.Primitives[i];
                if (primitive.MaterialIndex < 0 || primitive.MaterialIndex >= scene.Materials.Count)
                    throw new InvalidDataException("Primitive material index is out of range.");
                indices[i] = primitive.PreparedIndices is { } data ? Data(data) : Indices(primitive.Indices);
            }
            Meshes.Add(mesh, new(attributes, indices, targets.ToArray()));
        }
        foreach (var skin in scene.Skins) Data(skin.InverseBindMatrices);
        foreach (var animation in scene.Animations)
            foreach (var channel in animation.Channels) { Data(channel.Times); Data(channel.Values); }
        foreach (var material in scene.Materials)
        {
            ct.ThrowIfCancellationRequested();
            if (material.BaseColorTexture is { } image) Image(image);
            if (material.UnityData is not { } unity) continue;
            Blob(unity.Json); Blob(unity.Original);
            foreach (var texture in unity.Textures)
                if (texture.Image is { } other) Image(other);
        }
        foreach (var clip in scene.AnimationClips) { Blob(clip.Yaml); Blob(clip.Original); }
    }

    private int Data(GltfAccessorData data)
    {
        if (DataAccessors.TryGetValue(data, out var found)) return found;
        var components = data.Type switch { "SCALAR" => 1, "VEC2" => 2, "VEC3" => 3, "VEC4" => 4, "MAT4" => 16,
            _ => throw new InvalidDataException("Unsupported glTF accessor type.") };
        var bytes = data.ComponentType switch { 5120 or 5121 => 1, 5122 or 5123 => 2, 5125 or 5126 => 4,
            _ => throw new InvalidDataException("Unsupported glTF accessor component.") };
        if (data.Count <= 0 || data.Source.Length != (long)data.Count * components * bytes)
            throw new InvalidDataException("glTF accessor source length does not match its count/type.");
        var view = AddView(data.Source.Length, data.Target, data.Source.CopyTo);
        var index = Accessors.Count;
        Accessors.Add(new(view, data.Count, data.Type, data.ComponentType, data.Min, data.Max));
        DataAccessors.Add(data, index); return index;
    }
    private void Image(GltfImage image)
    {
        if (ImageIndices.ContainsKey(image)) return;
        ImageIndices.Add(image, Images.Count); Images.Add(image);
        if (_options.TextureStorage == ModelTextureStorage.External)
        {
            ImageUris.Add(image, ValidateExternalUri(_options.ExternalImageUri!(image)));
            return;
        }
        if (image.Source is { } data) ImageViews.Add(image, AddView(data.Length, null, data.CopyTo));
        else
        {
            using var source = FileSource.Open(image.Path);
            ImageViews.Add(image, AddView(source.Length, null, (stream, token) =>
            { using var input = FileSource.Open(image.Path); input.CopyTo(stream, token); }));
        }
    }
    private static string ValidateExternalUri(string uri)
    {
        if (string.IsNullOrWhiteSpace(uri))
            throw new InvalidDataException("An external glTF image URI cannot be empty.");
        if (uri.Contains('\\'))
            throw new InvalidDataException($"External glTF image URI '{uri}' must use '/' separators.");
        if (uri[0] == '/' || uri.Contains(':'))
            throw new InvalidDataException($"External glTF image URI '{uri}' must be relative.");
        var leadingParents = 0;
        var atStart = true;
        var hasName = false;
        foreach (var segment in uri.Split('/'))
        {
            if (segment.Length == 0 || segment == ".")
                throw new InvalidDataException($"External glTF image URI '{uri}' contains an empty or current segment.");
            if (segment == "..")
            {
                if (!atStart || leadingParents >= 1)
                    throw new InvalidDataException($"External glTF image URI '{uri}' escapes its model directory.");
                leadingParents++;
                continue;
            }
            atStart = false;
            hasName = true;
        }
        if (!hasName) throw new InvalidDataException($"External glTF image URI '{uri}' names no file.");
        return uri;
    }
    private void Blob(IRandomAccessSource source)
    { if (!BlobViews.ContainsKey(source)) BlobViews.Add(source, AddView(source.Length, null, source.CopyTo)); }

    private int Floats(float[] values, int sourceDimension, int dimension, int count, string type,
        GltfFloatConversion conversion, bool bounds)
    {
        if (sourceDimension <= 0 || (long)count * sourceDimension > values.Length)
            throw new InvalidDataException("glTF attribute dimensions exceed the source.");
        var key = ((object)values, type, (int)conversion);
        if (_arrays.TryGetValue(key, out var found)) return found;
        double[]? min = null, max = null;
        if (bounds)
        {
            min = [double.MaxValue, double.MaxValue, double.MaxValue]; max = [double.MinValue, double.MinValue, double.MinValue];
            // Restrict the scan to the emitted prefix and honour the declared source stride instead
            // of assuming 3 components or reading trailing data that is not exported.
            var emitted = count * sourceDimension;
            for (var i = 0; i < emitted; i++)
            {
                if (!float.IsFinite(values[i])) throw new InvalidDataException("Mesh position is nonfinite.");
                var axis = i % sourceDimension;
                if (axis >= 3) continue;
                var value = axis == 0 ? -values[i] : values[i];
                min[axis] = Math.Min(min[axis], value); max[axis] = Math.Max(max[axis], value);
            }
        }
        var view = AddView((long)count * dimension * 4, 34962,
            (stream, ct) => GltfArrayWriter.Floats(stream, values, sourceDimension, dimension, count, conversion, ct));
        var index = Accessors.Count; Accessors.Add(new(view, count, type, 5126, min, max)); _arrays.Add(key, index); return index;
    }
    private int Indices(uint[] values)
    {
        if (values.Length == 0 || values.Length % 3 != 0) throw new InvalidDataException("Triangle index count is invalid.");
        var key = ((object)values, "SCALAR", 0);
        if (_arrays.TryGetValue(key, out var found)) return found;
        uint min = uint.MaxValue, max = 0;
        foreach (var value in values) { min = Math.Min(min, value); max = Math.Max(max, value); }
        var view = AddView((long)values.Length * 4, 34963, (stream, ct) => GltfArrayWriter.UInts(stream, values, false, ct));
        var index = Accessors.Count; Accessors.Add(new(view, values.Length, "SCALAR", 5125, [min], [max]));
        _arrays.Add(key, index); return index;
    }
    private int AddView(long length, int? target, Action<Stream, CancellationToken> write)
    {
        if (length <= 0) throw new InvalidDataException("glTF bufferView must contain data.");
        var offset = checked((ByteLength + 3) & ~3L); var index = Views.Count;
        Views.Add(new(offset, length, target, write)); ByteLength = checked(offset + length); return index;
    }
    public void WriteBinary(Stream output, CancellationToken ct)
    {
        var start = output.Position;
        foreach (var view in Views)
        {
            ct.ThrowIfCancellationRequested();
            while (output.Position - start < view.Offset) output.WriteByte(0);
            view.Write(output, ct);
            if (output.Position - start != view.Offset + view.Length)
                throw new InvalidDataException("GLB bufferView writer emitted an incorrect length.");
        }
    }
}
