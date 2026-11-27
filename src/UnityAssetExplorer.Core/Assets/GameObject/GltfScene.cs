namespace UnityAssetExplorer.Core.Assets.GameObject;

/// <summary>
/// A resolved GLB scene: the node tree plus the geometry/material data that may be attached to it.
/// The model is produced by <see cref="GltfSceneBuilder"/> so the writer never touches the asset
/// catalog and can be tested with hand-built geometry.
/// </summary>
public sealed class GltfScene : IDisposable
{
    public GltfScene(
        HierarchyNode root,
        IReadOnlyList<GltfMesh> meshes,
        IReadOnlyDictionary<HierarchyNode, GltfMesh> nodeMeshes,
        IReadOnlyList<GltfMaterial> materials)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(meshes);
        ArgumentNullException.ThrowIfNull(nodeMeshes);
        ArgumentNullException.ThrowIfNull(materials);
        Root = root;
        Meshes = meshes;
        NodeMeshes = nodeMeshes;
        Materials = materials;
    }

    public HierarchyNode Root { get; }

    /// <summary>Unique mesh objects; node instances may share one.</summary>
    public IReadOnlyList<GltfMesh> Meshes { get; }

    public IReadOnlyDictionary<HierarchyNode, GltfMesh> NodeMeshes { get; }

    public IReadOnlyList<GltfMaterial> Materials { get; }
    public IReadOnlyList<GltfSkin> Skins { get; init; } = [];
    public IReadOnlyDictionary<HierarchyNode, GltfSkin> NodeSkins { get; init; } =
        new Dictionary<HierarchyNode, GltfSkin>(ReferenceEqualityComparer.Instance);
    public IReadOnlyDictionary<HierarchyNode, float[]> NodeWeights { get; init; } =
        new Dictionary<HierarchyNode, float[]>(ReferenceEqualityComparer.Instance);
    public IReadOnlyList<GltfAnimation> Animations { get; init; } = [];
    public IReadOnlyList<GltfClipAttachment> AnimationClips { get; init; } = [];
    /// <summary>Identity mesh roots for skins; glTF ignores transforms on skinned mesh nodes.</summary>
    public IReadOnlyList<HierarchyNode> ExtraRoots { get; init; } = [];
    public IReadOnlyDictionary<HierarchyNode, HierarchyNode> MeshAttachments { get; init; } =
        new Dictionary<HierarchyNode, HierarchyNode>(ReferenceEqualityComparer.Instance);
    internal ModelExportResources? OwnedResources { get; init; }
    public void Dispose() => OwnedResources?.Dispose();
}

/// <summary>Geometry and one primitive per exported Unity submesh.</summary>
public sealed class GltfMesh
{
    internal GltfMesh(string name, PreparedGltfGeometry geometry, IReadOnlyList<GltfPrimitive> primitives)
    { Name = name; Geometry = geometry; Primitives = primitives; Positions = []; }
    public GltfMesh(
        string name,
        float[] positions,
        float[]? normals,
        float[]? uvs,
        int uvDimension,
        IReadOnlyList<GltfPrimitive> primitives)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(positions);
        ArgumentNullException.ThrowIfNull(primitives);
        Name = name;
        Positions = positions;
        Normals = normals;
        Uvs = uvs;
        UvDimension = uvDimension;
        Primitives = primitives;
    }

    public string Name { get; }

    /// <summary>Unity-space XYZ triples; the writer applies the glTF X mirror.</summary>
    public float[] Positions { get; }

    public float[]? Normals { get; }

    public float[]? Uvs { get; }

    public int UvDimension { get; }

    public IReadOnlyList<GltfPrimitive> Primitives { get; }
    internal PreparedGltfGeometry? Geometry { get; }
}

/// <summary>Triangle indices after Unity topology conversion and base-vertex application.</summary>
public sealed class GltfPrimitive
{
    internal GltfPrimitive(GltfAccessorData indices, int materialIndex, int mode)
    { PreparedIndices = indices; MaterialIndex = materialIndex; Mode = mode; Indices = []; }
    public GltfPrimitive(uint[] indices, int materialIndex)
    {
        ArgumentNullException.ThrowIfNull(indices);
        Indices = indices;
        MaterialIndex = materialIndex;
    }

    public uint[] Indices { get; }

    public int MaterialIndex { get; }
    public int Mode { get; } = 4;
    internal GltfAccessorData? PreparedIndices { get; }
}

/// <summary>A glTF metallic/roughness material resolved from a Unity Material.</summary>
public sealed class GltfMaterial
{
    public static GltfMaterial Default { get; } = new(
        "Default", [1f, 1f, 1f, 1f], 0f, 1f, "OPAQUE", 0.5f, false, [0f, 0f, 0f], null);

    public GltfMaterial(
        string name,
        float[] baseColorFactor,
        float metallicFactor,
        float roughnessFactor,
        string alphaMode,
        float alphaCutoff,
        bool doubleSided,
        float[] emissiveFactor,
        GltfImage? baseColorTexture)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(baseColorFactor);
        ArgumentNullException.ThrowIfNull(alphaMode);
        ArgumentNullException.ThrowIfNull(emissiveFactor);
        Name = name;
        BaseColorFactor = baseColorFactor;
        MetallicFactor = metallicFactor;
        RoughnessFactor = roughnessFactor;
        AlphaMode = alphaMode;
        AlphaCutoff = alphaCutoff;
        DoubleSided = doubleSided;
        EmissiveFactor = emissiveFactor;
        BaseColorTexture = baseColorTexture;
    }

    public string Name { get; }

    public float[] BaseColorFactor { get; }

    public float MetallicFactor { get; }

    public float RoughnessFactor { get; }

    public string AlphaMode { get; }

    public float AlphaCutoff { get; }

    public bool DoubleSided { get; }

    public float[] EmissiveFactor { get; }

    public GltfImage? BaseColorTexture { get; }
    public GltfUnityMaterial? UnityData { get; init; }
    internal IReadOnlyList<GltfUnityTexture> UnityTextures { get; init; } = [];

    internal GltfMaterial WithUnityData(GltfUnityMaterial data)
        => new(Name, BaseColorFactor, MetallicFactor, RoughnessFactor, AlphaMode, AlphaCutoff,
            DoubleSided, EmissiveFactor, BaseColorTexture) { UnityData = data, UnityTextures = UnityTextures };
}

/// <summary>A PNG file prepared in the session cache; the writer streams it into the BIN chunk.</summary>
public sealed class GltfImage
{
    public GltfImage(string name, string path)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        Name = name;
        Path = path;
    }

    public GltfImage(string name, Core.IO.IRandomAccessSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        Name = name; Path = source.Name; Source = source;
    }

    public string Name { get; }

    public string Path { get; }
    /// <summary>Borrowed complete PNG data, including virtual cache entries; not a physical file assumption.</summary>
    public Core.IO.IRandomAccessSource? Source { get; }
}
