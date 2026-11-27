using UnityAssetExplorer.Core.Assets.Common;
using UnityAssetExplorer.Core.Diagnostics;
using UnityAssetExplorer.Core.Formats.SerializedFile;
using UnityAssetExplorer.Core.Session;

namespace UnityAssetExplorer.Core.Assets.GameObject;

public static partial class SceneHierarchy
{
    /// <summary>
    /// Reads a selected GameObject subtree and its ancestor TRS chain. Ancestor siblings and
    /// renderers are outside the model scope. The ordinary forest API remains explicitly available.
    /// </summary>
    internal static HierarchyPlan BuildScopedPlan(AssetCatalog catalog, AssetEntry root,
        HierarchyReadCache reads, DiagnosticBag diagnostics, CancellationToken cancellationToken)
    {
        if (root.ClassId != (int)ClassId.GameObject) throw new InvalidDataException("Model owner is not a GameObject.");
        var entries = new List<AssetEntry>();
        var included = new HashSet<(AssetFile, long)>();
        var renderScope = new HashSet<(AssetFile, long)>();
        var stack = new Stack<AssetEntry>();
        stack.Push(root);
        while (stack.TryPop(out var entry))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var key = (entry.File, entry.PathId);
            if (!included.Add(key)) continue;
            entries.Add(entry); renderScope.Add(key);
            var transformEntry = TryTransform(entry);
            if (transformEntry is null) continue;
            TransformView transform;
            try { transform = reads.Transform(transformEntry); }
            catch (Exception ex) when (IsScopedReadFailure(ex)) { continue; }
            // Only mutually consistent child links can enlarge the selected model scope.
            for (var i = transform.Children.Count - 1; i >= 0; i--)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var child = catalog.Resolve(transform.Children[i], transformEntry.File);
                if (child?.ClassId is not ((int)ClassId.Transform) and not ((int)ClassId.RectTransform)) continue;
                try
                {
                    var childView = reads.Transform(child);
                    if (!SameIdentity(catalog.Resolve(childView.Father, child.File), transformEntry)) continue;
                    var owner = catalog.Resolve(childView.GameObject, child.File);
                    if (owner?.ClassId == (int)ClassId.GameObject && SameIdentity(TryTransform(owner), child)) stack.Push(owner);
                }
                catch (Exception ex) when (IsScopedReadFailure(ex)) { }
            }
        }

        var current = TryTransform(root);
        var ancestors = new HashSet<(AssetFile, long)>();
        while (current is not null && ancestors.Add((current.File, current.PathId)))
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var view = reads.Transform(current);
                if (view.Father.IsNull) break;
                var parent = catalog.Resolve(view.Father, current.File);
                if (parent?.ClassId is not ((int)ClassId.Transform) and not ((int)ClassId.RectTransform)) break;
                var parentView = reads.Transform(parent);
                var owner = catalog.Resolve(parentView.GameObject, parent.File);
                if (owner?.ClassId != (int)ClassId.GameObject) break;
                if (included.Add((owner.File, owner.PathId))) entries.Add(owner);
                if (!SameIdentity(TryTransform(owner), parent)) break;
                // Do not walk above a non-bidirectional edge and accidentally import its family.
                if (!parentView.Children.Any(p => SameIdentity(catalog.Resolve(p, parent.File), current))) break;
                current = parent;
            }
            catch (Exception ex) when (IsScopedReadFailure(ex)) { break; }
        }
        return new Builder(catalog, diagnostics, cancellationToken, entries, reads, renderScope).Build();

        AssetEntry? TryTransform(AssetEntry entry)
        {
            try
            {
                var view = reads.GameObject(entry);
                AssetEntry? transform = null;
                foreach (var pointer in view.Components)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var candidate = catalog.Resolve(pointer, entry.File);
                    if (candidate?.ClassId is not ((int)ClassId.Transform) and not ((int)ClassId.RectTransform)) continue;
                    if (transform is not null) return null;
                    transform = candidate;
                }
                if (transform is null) return null;
                var transformView = reads.Transform(transform);
                return SameIdentity(catalog.Resolve(transformView.GameObject, transform.File), entry) ? transform : null;
            }
            catch (Exception ex) when (IsScopedReadFailure(ex)) { return null; }
        }
    }

    private static bool SameIdentity(AssetEntry? left, AssetEntry right)
        => left is not null && ReferenceEquals(left.File, right.File) && left.PathId == right.PathId;
    private static bool IsScopedReadFailure(Exception ex)
        => ex is InvalidDataException or IOException or NotSupportedException or ArgumentException or OverflowException;
}
