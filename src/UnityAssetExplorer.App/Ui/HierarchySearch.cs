using UnityAssetExplorer.Core.Assets.GameObject;

namespace UnityAssetExplorer.App.Ui;

/// <summary>Iterative metadata search; the virtual tree only expands the returned path.</summary>
internal static class HierarchySearch
{
    public static HierarchyNode[] FindPath(IReadOnlyList<HierarchyNode> roots, string query,
        CancellationToken cancellationToken = default)
    {
        var pending = new Stack<(HierarchyNode Node, bool Leaving)>();
        var path = new List<HierarchyNode>();
        for (var root = roots.Count - 1; root >= 0; root--) pending.Push((roots[root], false));
        while (pending.TryPop(out var work))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (work.Leaving) { path.RemoveAt(path.Count - 1); continue; }
            path.Add(work.Node);
            if (work.Node.Name.Contains(query, StringComparison.OrdinalIgnoreCase)) return [.. path];
            pending.Push((work.Node, true));
            for (var child = work.Node.Children.Count - 1; child >= 0; child--) pending.Push((work.Node.Children[child], false));
        }
        return [];
    }
}
