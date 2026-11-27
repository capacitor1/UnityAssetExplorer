using UnityAssetExplorer.Core.Assets.MeshFilter;
using UnityAssetExplorer.Core.Assets.MeshRenderer;
using UnityAssetExplorer.Core.Assets.SkinnedMeshRenderer;
using UnityAssetExplorer.Core.Session;

namespace UnityAssetExplorer.Core.Assets.GameObject;

/// <summary>One GameObject/Transform pair. File identity is retained even when path IDs repeat.</summary>
public sealed record HierarchyNode(
    long PathId,
    string Name,
    TransformView? Transform,
    IReadOnlyList<HierarchyNode> Children)
{
    public AssetEntry? Entry { get; init; }

    public GameObjectView? GameObject { get; init; }
    public AssetEntry? TransformEntry { get; init; }
    public AssetEntry? MeshFilterEntry { get; init; }
    public AssetEntry? MeshRendererEntry { get; init; }
    public AssetEntry? SkinnedMeshRendererEntry { get; init; }
    public SkinnedMeshRendererView? SkinnedMeshRenderer { get; init; }

    /// <summary>Optional mesh reference; the geometry is read lazily by the GLB scene builder.</summary>
    public MeshFilterView? MeshFilter { get; init; }

    /// <summary>Optional renderer/material table; not required for a node to be exported.</summary>
    public MeshRendererView? MeshRenderer { get; init; }
}
