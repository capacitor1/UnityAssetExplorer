using UnityAssetExplorer.Core.Assets.Animation.AnimationClip;
using UnityAssetExplorer.Core.Assets.Animation.Common;
using UnityAssetExplorer.Core.Assets.GameObject;

namespace UnityAssetExplorer.Core.Assets.Animation.Animator;

/// <summary>One relative-path index per Animator, with collision/duplicate detection.</summary>
internal sealed class HierarchyPathIndex
{
    private readonly Dictionary<string, HierarchyNode?> _paths = new(StringComparer.Ordinal);
    private readonly Dictionary<uint, HierarchyNode?> _hashes = [];
    public Dictionary<uint, string> Names { get; } = [];
    public HierarchyPathIndex(HierarchyNode root, CancellationToken ct)
    {
        var stack = new Stack<(HierarchyNode Node, string Path)>();
        stack.Push((root, string.Empty));
        while (stack.TryPop(out var item))
        {
            ct.ThrowIfCancellationRequested();
            var hash = AnimationHash.Compute(item.Path);
            if (!_paths.TryAdd(item.Path, item.Node)) _paths[item.Path] = null;
            if (_hashes.TryAdd(hash, item.Node)) Names.Add(hash, item.Path);
            else { _hashes[hash] = null; Names.Remove(hash); }
            for (var i = item.Node.Children.Count - 1; i >= 0; i--)
            {
                var child = item.Node.Children[i];
                stack.Push((child, item.Path.Length == 0 ? child.Name : item.Path + "/" + child.Name));
            }
        }
    }
    public HierarchyNode? Find(AnimationCurveData curve)
        => curve.Path is { } path ? _paths.GetValueOrDefault(path) : _hashes.GetValueOrDefault(curve.PathHash);
    public AnimationBindingNames BindingNames => new() { Paths = Names };
}
