using UnityAssetExplorer.Core.Assets.GameObject;

namespace UnityAssetExplorer.Core.Export;

/// <summary>
/// Host-neutral binary FBX input. Geometry accessors stay borrowed from the model resources for
/// the duration of the synchronous native call; no exporter-owned byte[] copy is made.
/// </summary>
public sealed class FbxExportModel : IDisposable
{
    private readonly List<IDisposable> _owned = [];
    private bool _disposed;

    public FbxExportModel(IReadOnlyList<FbxExportNode> nodes, IReadOnlyList<FbxExportMesh> meshes,
        IReadOnlyList<FbxExportMaterial> materials, IReadOnlyList<FbxExportSkin> skins,
        IReadOnlyList<FbxExportAnimation> animations)
    {
        Nodes = nodes;
        Meshes = meshes;
        Materials = materials;
        Skins = skins;
        Animations = animations;
    }

    public IReadOnlyList<FbxExportNode> Nodes { get; }
    public IReadOnlyList<FbxExportMesh> Meshes { get; }
    public IReadOnlyList<FbxExportMaterial> Materials { get; }
    public IReadOnlyList<FbxExportSkin> Skins { get; }
    public IReadOnlyList<FbxExportAnimation> Animations { get; }

    internal void Own(IDisposable resource) => _owned.Add(resource);

    internal void TakeOwnershipFrom(FbxExportModel source)
    {
        _owned.AddRange(source._owned);
        source._owned.Clear();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        foreach (var resource in _owned) resource.Dispose();
        _owned.Clear();
    }
}

/// <summary>Unity/AnimeStudio FBX convention: X-mirrored position and (x,-y,-z,w) rotation.</summary>
public sealed record FbxExportNode(
    string Name,
    int Parent,
    float PositionX, float PositionY, float PositionZ,
    float RotationX, float RotationY, float RotationZ, float RotationW,
    float ScaleX, float ScaleY, float ScaleZ,
    int Mesh,
    int Skin);

public sealed record FbxExportPrimitive(GltfAccessorData Indices, int Material);

public sealed record FbxExportMesh(
    string Name,
    GltfAccessorData Positions,
    GltfAccessorData? Normals,
    GltfAccessorData? Uvs,
    GltfAccessorData? Joints,
    GltfAccessorData? Weights,
    IReadOnlyList<FbxExportPrimitive> Primitives);

public sealed record FbxExportMaterial(string Name, float[] BaseColor, string? TexturePath);

public sealed record FbxExportSkin(IReadOnlyList<int> JointNodeIndices, GltfAccessorData InverseBindMatrices);

public sealed record FbxExportAnimationChannel(
    int Node, string Path, GltfAccessorData Times, GltfAccessorData Values, string Interpolation);

public sealed record FbxExportAnimation(string Name, IReadOnlyList<FbxExportAnimationChannel> Channels);

/// <summary>
/// Optional host-owned FBX backend. Core never references the native assembly; a host registers
/// an implementation in <see cref="ExportOptions.FbxExporter"/> when FBX output is enabled.
/// </summary>
public interface IFbxExporter
{
    bool IsAvailable { get; }
    string? UnavailableReason { get; }

    /// <summary>Writes a binary FBX file. Cancellation is checked between vertices/keys.</summary>
    void Export(string path, FbxExportModel model, CancellationToken cancellationToken = default);
}
