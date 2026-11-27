using UnityAssetExplorer.Core.Session;

namespace UnityAssetExplorer.Core.Assets.GameObject;

/// <summary>
/// An immutable, explicitly built forest. A batch shares this plan rather than reparsing each
/// GameObject and its ancestors. It owns no sources and must not outlive its asset session.
/// </summary>
public sealed class HierarchyPlan
{
    private readonly Dictionary<(AssetFile File, long PathId), HierarchyNode> _roots;
    private readonly Dictionary<(AssetFile File, long PathId), string> _failures;
    private readonly Dictionary<(AssetFile File, long PathId), HierarchyNode> _nodes = [];
    private readonly Dictionary<(AssetFile File, long PathId), HierarchyNode> _transforms = [];
    private readonly Dictionary<HierarchyNode, HierarchyNode> _parents = new(ReferenceEqualityComparer.Instance);

    internal HierarchyPlan(
        IReadOnlyList<HierarchyNode> roots,
        int nodeCount,
        Dictionary<(AssetFile File, long PathId), string> failures)
    {
        Roots = roots;
        NodeCount = nodeCount;
        _failures = failures;
        _roots = new Dictionary<(AssetFile File, long PathId), HierarchyNode>(roots.Count);
        foreach (var root in roots)
        {
            if (root.Entry is { } entry)
            {
                _roots.TryAdd((entry.File, entry.PathId), root);
            }
        }
        var stack = new Stack<HierarchyNode>();
        foreach (var root in roots) stack.Push(root);
        // Corrupt input may pair one Transform/child with several GameObjects; keep the first
        // occurrence so one ambiguous link cannot fail the whole immutable plan.
        while (stack.TryPop(out var node))
        {
            if (node.Entry is { } entry) _nodes.TryAdd((entry.File, entry.PathId), node);
            if (node.TransformEntry is { } transform) _transforms.TryAdd((transform.File, transform.PathId), node);
            foreach (var child in node.Children) { _parents.TryAdd(child, node); stack.Push(child); }
        }
    }

    public IReadOnlyList<HierarchyNode> Roots { get; }

    /// <summary>Number of successfully parsed nodes, including diagnosed orphan subtrees.</summary>
    public int NodeCount { get; }

    /// <summary>O(1) lookup for Animator owners (which need not be scene roots).</summary>
    public HierarchyNode? GetNode(AssetEntry entry) => _nodes.GetValueOrDefault((entry.File, entry.PathId));
    public HierarchyNode? GetTransformNode(AssetEntry entry) => _transforms.GetValueOrDefault((entry.File, entry.PathId));
    public HierarchyNode? GetParent(HierarchyNode node) => _parents.GetValueOrDefault(node);

    /// <summary>Returns null for child GameObjects or objects that could not be parsed.</summary>
    public HierarchyNode? GetRoot(AssetEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return _roots.GetValueOrDefault((entry.File, entry.PathId));
    }

    /// <summary>Returns the parse failure for an object, or null when it is a valid root/child.</summary>
    public string? GetFailure(AssetEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return _failures.GetValueOrDefault((entry.File, entry.PathId));
    }
}
