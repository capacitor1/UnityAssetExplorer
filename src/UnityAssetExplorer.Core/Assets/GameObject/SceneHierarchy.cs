using System.Collections.Concurrent;
using UnityAssetExplorer.Core.Assets.MeshFilter;
using UnityAssetExplorer.Core.Assets.MeshRenderer;
using UnityAssetExplorer.Core.Assets.SkinnedMeshRenderer;
using UnityAssetExplorer.Core.Diagnostics;
using UnityAssetExplorer.Core.Formats.SerializedFile;
using UnityAssetExplorer.Core.IO.Cache;
using UnityAssetExplorer.Core.Session;

namespace UnityAssetExplorer.Core.Assets.GameObject;

/// <summary>
/// Rebuilds a forest from mutually consistent Transform links. Every pointer is resolved relative
/// to the file that serialized it. Corrupt objects are isolated; malformed links never hide an
/// otherwise readable subtree or cause repeated/exponential traversal.
/// </summary>
public static partial class SceneHierarchy
{
    /// <summary>Builds every root GameObject in catalog order.</summary>
    public static IReadOnlyList<HierarchyNode> Build(
        AssetCatalog catalog,
        DiagnosticBag? diagnostics = null,
        CancellationToken cancellationToken = default)
        => BuildPlan(catalog, diagnostics, cancellationToken).Roots;

    /// <summary>Parses each GameObject/Transform once for an explicitly requested forest.</summary>
    public static HierarchyPlan BuildPlan(
        AssetCatalog catalog,
        DiagnosticBag? diagnostics = null,
        CancellationToken cancellationToken = default)
        => BuildPlan(catalog, 1, null, diagnostics, cancellationToken: cancellationToken);

    /// <summary>
    /// Parses GameObjects in bounded parallel ranges while preserving catalog order, diagnostics
    /// and cycle-breaking order. <paramref name="maxDegreeOfParallelism"/> is a scheduling policy,
    /// not an input limit; -1 selects the TPL default. <paramref name="readCache"/> optionally
    /// binds one 64 KiB VFS read window per worker range; it never changes parsed results.
    /// </summary>
    public static HierarchyPlan BuildPlan(
        AssetCatalog catalog,
        int maxDegreeOfParallelism,
        IProgress<HierarchyBuildProgress>? progress,
        DiagnosticBag? diagnostics = null,
        TempCache? readCache = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        if (maxDegreeOfParallelism <= 0 && maxDegreeOfParallelism != -1)
            throw new ArgumentOutOfRangeException(nameof(maxDegreeOfParallelism));
        cancellationToken.ThrowIfCancellationRequested();
        return new Builder(catalog, diagnostics, cancellationToken, maxDegreeOfParallelism: maxDegreeOfParallelism,
            progress: progress, readCache: readCache).Build();
    }

    /// <summary>
    /// Builds the tree rooted at <paramref name="entry"/>, or returns null when the GameObject is a
    /// valid child. Orphans become diagnosed roots; their local TRS is not claimed to be world TRS.
    /// </summary>
    public static HierarchyNode? TryBuildRoot(
        AssetCatalog catalog,
        AssetEntry entry,
        DiagnosticBag? diagnostics = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(entry);
        if (entry.ClassId != (int)ClassId.GameObject)
        {
            throw new ArgumentException("The hierarchy root must be a GameObject.", nameof(entry));
        }

        var plan = BuildPlan(catalog, diagnostics, cancellationToken);
        if (plan.GetFailure(entry) is { } failure)
        {
            throw new InvalidDataException(failure);
        }

        return plan.GetRoot(entry);
    }

    /// <summary>Finds the Transform or RectTransform component of a GameObject.</summary>
    public static AssetEntry? FindTransform(
        AssetCatalog catalog, AssetEntry gameObjectEntry, GameObjectView view,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(gameObjectEntry);
        ArgumentNullException.ThrowIfNull(view);
        foreach (var component in view.Components)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var candidate = catalog.Resolve(component, gameObjectEntry.File);
            if (candidate is not null &&
                candidate.ClassId is (int)ClassId.Transform or (int)ClassId.RectTransform)
            {
                return candidate;
            }
        }

        return null;
    }

    private sealed class Builder(
        AssetCatalog catalog, DiagnosticBag? diagnostics, CancellationToken cancellationToken,
        IReadOnlyList<AssetEntry>? scopedEntries = null, HierarchyReadCache? sharedReads = null,
        HashSet<(AssetFile, long)>? renderScope = null, int maxDegreeOfParallelism = 1,
        IProgress<HierarchyBuildProgress>? progress = null, TempCache? readCache = null)
    {
        private readonly List<Node> _nodes = [];
        private readonly Dictionary<(AssetFile File, long PathId), Node> _byTransform = [];
        private readonly Dictionary<(AssetFile File, long PathId), string> _failures = [];
        private long _lastReadProgress;

        public HierarchyPlan Build()
        {
            ReadNodes();
            ResolveParents();
            ResolveChildren();
            BreakCycles();
            ReportProgress(HierarchyBuildStage.Finalizing, 0, 1);
            var plan = Freeze();
            ReportProgress(HierarchyBuildStage.Finalizing, 1, 1);
            return plan;
        }

        private void ReadNodes()
        {
            var seen = new HashSet<(AssetFile File, long PathId)>();
            var duplicates = new HashSet<(AssetFile File, long PathId)>();
            var gameObjects = new List<AssetEntry>();
            foreach (var entry in scopedEntries ?? catalog.Entries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (entry.ClassId != (int)ClassId.GameObject)
                {
                    continue;
                }

                gameObjects.Add(entry);
                if (!seen.Add((entry.File, entry.PathId)))
                {
                    duplicates.Add((entry.File, entry.PathId));
                }
            }

            var count = gameObjects.Count;
            var nodes = new Node?[count];
            var failures = new string?[count];
            var reports = new List<Diagnostic>?[count];
            var completed = 0;
            ReportProgress(HierarchyBuildStage.ReadingNodes, 0, count);
            // Batch size is a scheduling/I/O locality policy, never an object or input limit.
            const int batchSize = 128;

            void ReadRange(int start, int end)
            {
                // Each worker range owns its optional VFS read window; the fixed 64 KiB size is
                // an I/O strategy, not an object/resource limit.
                using var window = readCache?.EnterReadWindow(64 << 10, cancellationToken);
                var sink = new DiagnosticSink();
                for (var i = start; i < end; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var entry = gameObjects[i];
                    var key = (entry.File, entry.PathId);
                    // Duplicates are reported once during the ordered merge below; do not parse
                    // an ambiguous identity twice in parallel.
                    if (duplicates.Contains(key))
                    {
                        continue;
                    }

                    try
                    {
                        var read = ReadNode(entry, sink);
                        nodes[i] = read.Node;
                        failures[i] = read.Failure;
                    }
                    catch (Exception ex) when (IsReadFailure(ex))
                    {
                        failures[i] = ex.Message;
                        sink.Error(entry, ex);
                    }

                    if (sink.Detach() is { Count: > 0 } items)
                    {
                        reports[i] = items;
                    }
                }

                var done = Interlocked.Add(ref completed, end - start);
                ReportProgress(HierarchyBuildStage.ReadingNodes, done, count, gameObjects[end - 1].File.DisplayPath);
            }

            if (count != 0)
            {
                if (maxDegreeOfParallelism == 1)
                {
                    for (var start = 0; start < count;)
                    {
                        var end = Math.Min(start + batchSize, count);
                        ReadRange(start, end);
                        start = end;
                    }
                }
                else
                {
                    Parallel.ForEach(Partitioner.Create(0, count, batchSize),
                        new ParallelOptions
                        {
                            MaxDegreeOfParallelism = maxDegreeOfParallelism,
                            CancellationToken = cancellationToken,
                        }, range => ReadRange(range.Item1, range.Item2));
                }
            }

            cancellationToken.ThrowIfCancellationRequested();

            // Publication stays in catalog order: diagnostics, duplicate failures, transform pairing
            // and node ordinals must not depend on which parallel worker finished first.
            for (var i = 0; i < count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var entry = gameObjects[i];
                var key = (entry.File, entry.PathId);
                if (duplicates.Contains(key))
                {
                    if (!_failures.ContainsKey(key))
                    {
                        var message = $"Duplicate GameObject pathId {entry.PathId} in the same file is ambiguous.";
                        _failures.Add(key, message);
                        Report(entry, message, DiagnosticSeverity.Error);
                    }

                    continue;
                }

                if (reports[i] is { } items)
                {
                    foreach (var diagnostic in items)
                    {
                        diagnostics?.Add(diagnostic);
                    }
                }

                if (failures[i] is { } failure)
                {
                    _failures[key] = failure;
                    continue;
                }

                var node = nodes[i];
                if (node is null)
                {
                    continue;
                }

                node.Ordinal = _nodes.Count;
                if (node.TransformEntry is { } transformEntry &&
                    !_byTransform.TryAdd((transformEntry.File, transformEntry.PathId), node))
                {
                    var message = "A Transform is paired with more than one GameObject.";
                    _failures[key] = message;
                    Report(entry, message, DiagnosticSeverity.Error);
                    continue;
                }

                _nodes.Add(node);
            }
        }

        private NodeRead ReadNode(AssetEntry entry, DiagnosticSink sink)
        {
            var gameObject = sharedReads?.GameObject(entry) ?? GameObjectView.Read(entry, cancellationToken);
            var includeRenderers = renderScope is null || renderScope.Contains((entry.File, entry.PathId));
            var components = FindComponents(entry, gameObject, includeRenderers, sink);
            var transformEntry = components.Transform;
            var transform = transformEntry is null ? null : ReadTransform(transformEntry, sink);
            if (transformEntry is not null && transform is null)
            {
                return new(null, "The GameObject's Transform could not be parsed.");
            }

            if (transformEntry is not null && transform is not null &&
                !Same(catalog.Resolve(transform.GameObject, transformEntry.File), entry))
            {
                var message = $"Transform {transformEntry.PathId} does not point back to GameObject {entry.PathId}.";
                sink.Error(entry, message);
                return new(null, message);
            }

            var meshFilter = ReadMeshFilter(components.MeshFilter, entry, sink);
            var meshRenderer = ReadMeshRenderer(components.MeshRenderer, entry, sink);
            var skin = ReadSkinnedMeshRenderer(components.SkinnedMeshRenderer, entry, sink);
            return new(new Node(entry, gameObject, transformEntry, transform, meshFilter, meshRenderer)
            {
                MeshFilterEntry = components.MeshFilter,
                MeshRendererEntry = components.MeshRenderer,
                SkinnedMeshRendererEntry = components.SkinnedMeshRenderer,
                SkinnedMeshRenderer = skin,
            }, null);
        }

        private ComponentSet FindComponents(AssetEntry entry, GameObjectView gameObject, bool includeRenderers,
            DiagnosticSink sink)
        {
            AssetEntry? transform = null;
            AssetEntry? meshFilter = null;
            AssetEntry? meshRenderer = null;
            AssetEntry? skin = null;
            foreach (var pointer in gameObject.Components)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var component = catalog.Resolve(pointer, entry.File);
                if (component is null)
                {
                    if (pointer.PathId != 0 && includeRenderers)
                    {
                        sink.Warning(entry, $"Component ({pointer.FileId}, {pointer.PathId}) is not in the loaded catalog.");
                    }

                    continue;
                }

                switch (component.ClassId)
                {
                    case (int)ClassId.Transform:
                    case (int)ClassId.RectTransform:
                        if (transform is not null)
                        {
                            throw new InvalidDataException($"GameObject {entry.PathId} has more than one Transform component.");
                        }

                        transform = component;
                        break;

                    case (int)ClassId.MeshFilter:
                        if (!includeRenderers) break;
                        if (meshFilter is not null)
                        {
                            throw new InvalidDataException($"GameObject {entry.PathId} has more than one MeshFilter.");
                        }
                        else
                        {
                            meshFilter = component;
                        }

                        break;

                    case (int)ClassId.MeshRenderer:
                        if (!includeRenderers) break;
                        if (meshRenderer is not null)
                        {
                            throw new InvalidDataException($"GameObject {entry.PathId} has more than one MeshRenderer.");
                        }
                        else
                        {
                            meshRenderer = component;
                        }

                        break;
                    case (int)ClassId.SkinnedMeshRenderer:
                        if (!includeRenderers) break;
                        if (skin is not null)
                            throw new InvalidDataException($"GameObject {entry.PathId} has more than one SkinnedMeshRenderer.");
                        skin = component;
                        break;
                }
            }

            return new ComponentSet(transform, meshFilter, meshRenderer, skin);
        }

        private MeshFilterView? ReadMeshFilter(AssetEntry? entry, AssetEntry gameObject, DiagnosticSink sink)
        {
            if (entry is null)
            {
                return null;
            }

            try
            {
                var view = sharedReads?.MeshFilter(entry) ?? MeshFilterView.Read(entry, cancellationToken);
                if (!Same(catalog.Resolve(view.GameObject, entry.File), gameObject))
                {
                    sink.Warning(entry, $"MeshFilter {entry.PathId} does not point back to GameObject {gameObject.PathId}.");
                    return null;
                }

                return view;
            }
            catch (Exception ex) when (IsReadFailure(ex))
            {
                sink.Error(entry, ex);
                return null;
            }
        }

        private MeshRendererView? ReadMeshRenderer(AssetEntry? entry, AssetEntry gameObject, DiagnosticSink sink)
        {
            if (entry is null)
            {
                return null;
            }

            try
            {
                var view = sharedReads?.MeshRenderer(entry) ?? MeshRendererView.Read(entry, cancellationToken);
                if (!Same(catalog.Resolve(view.GameObject, entry.File), gameObject))
                {
                    sink.Warning(entry, $"MeshRenderer {entry.PathId} does not point back to GameObject {gameObject.PathId}.");
                    return null;
                }

                return view;
            }
            catch (Exception ex) when (IsReadFailure(ex))
            {
                sink.Error(entry, ex);
                return null;
            }
        }

        private readonly record struct ComponentSet(
            AssetEntry? Transform, AssetEntry? MeshFilter, AssetEntry? MeshRenderer, AssetEntry? SkinnedMeshRenderer);

        private readonly record struct NodeRead(Node? Node, string? Failure);

        private SkinnedMeshRendererView? ReadSkinnedMeshRenderer(AssetEntry? entry, AssetEntry gameObject,
            DiagnosticSink sink)
        {
            if (entry is null) return null;
            try
            {
                var view = sharedReads?.Skin(entry) ?? SkinnedMeshRendererView.Read(entry, cancellationToken);
                if (!Same(catalog.Resolve(view.GameObject, entry.File), gameObject))
                {
                    sink.Warning(entry, $"SkinnedMeshRenderer {entry.PathId} does not point back to GameObject {gameObject.PathId}.");
                    return null;
                }
                return view;
            }
            catch (Exception ex) when (IsReadFailure(ex))
            {
                sink.Error(entry, ex);
                return null;
            }
        }

        private TransformView? ReadTransform(AssetEntry entry, DiagnosticSink sink)
        {
            try
            {
                var view = sharedReads?.Transform(entry) ?? TransformView.Read(entry, cancellationToken);
                view.ValidateGltfTransform();
                return view;
            }
            catch (Exception ex) when (IsReadFailure(ex))
            {
                sink.Error(entry, ex);
                return null;
            }
        }

        private void ResolveParents()
        {
            var total = _nodes.Count;
            ReportProgress(HierarchyBuildStage.ResolvingParents, 0, total);
            for (var i = 0; i < total; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var node = _nodes[i];
                if (node.TransformEntry is { } owner && node.Transform is { } transform &&
                    transform.Father.PathId != 0)
                {
                    var parentEntry = catalog.Resolve(transform.Father, owner.File);
                    if (parentEntry is null)
                    {
                        Report(owner, $"Parent ({transform.Father.FileId}, {transform.Father.PathId}) is missing; " +
                            "the subtree is retained as a root in local coordinates.");
                    }
                    else if (_byTransform.TryGetValue((parentEntry.File, parentEntry.PathId), out var parent))
                    {
                        node.ExpectedParent = parent;
                    }
                    else
                    {
                        Report(owner, $"Parent {parentEntry.TypeName} {parentEntry.PathId} is not a valid paired Transform; " +
                            "the subtree is retained as a root in local coordinates.");
                    }
                }

                if (((i + 1) & 2047) == 0)
                {
                    ReportProgress(HierarchyBuildStage.ResolvingParents, i + 1, total);
                }
            }

            ReportProgress(HierarchyBuildStage.ResolvingParents, total, total);
        }

        private void ResolveChildren()
        {
            var total = _nodes.Count;
            ReportProgress(HierarchyBuildStage.ResolvingChildren, 0, total);
            // Reused across nodes; a fresh HashSet per GameObject is pure Gen0 churn on large scenes.
            var seen = new HashSet<(AssetFile File, long PathId)>();
            for (var index = 0; index < total; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var node = _nodes[index];
                if (node.TransformEntry is not { } owner || node.Transform is not { } transform)
                {
                    if (((index + 1) & 2047) == 0)
                    {
                        ReportProgress(HierarchyBuildStage.ResolvingChildren, index + 1, total);
                    }

                    continue;
                }

                seen.Clear();
                foreach (var pointer in transform.Children)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var childEntry = catalog.Resolve(pointer, owner.File);
                    // Ancestors supply TRS only. Their unselected siblings are neither hydrated
                    // nor diagnosed as missing model nodes merely because this is a scoped plan.
                    if (renderScope is not null && !renderScope.Contains((node.Entry.File, node.Entry.PathId)) &&
                        (childEntry is null || !_byTransform.ContainsKey((childEntry.File, childEntry.PathId))))
                        continue;
                    if (childEntry is null)
                    {
                        Report(owner, $"Child Transform ({pointer.FileId}, {pointer.PathId}) is missing; the link was omitted.");
                        continue;
                    }

                    var key = (childEntry.File, childEntry.PathId);
                    if (!seen.Add(key))
                    {
                        Report(owner, $"Duplicate child Transform {childEntry.PathId}; the repeated link was omitted.");
                        continue;
                    }

                    if (!_byTransform.TryGetValue(key, out var child))
                    {
                        Report(owner, $"Child {childEntry.TypeName} {childEntry.PathId} is not a valid paired Transform; the link was omitted.");
                        continue;
                    }

                    if (!ReferenceEquals(child.ExpectedParent, node))
                    {
                        Report(owner, $"Child Transform {childEntry.PathId} has a different m_Father; the link was omitted.");
                        continue;
                    }

                    child.Parent = node;
                    node.Children.Add(child);
                }

                if (((index + 1) & 2047) == 0)
                {
                    ReportProgress(HierarchyBuildStage.ResolvingChildren, index + 1, total);
                }
            }

            for (var index = 0; index < total; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var node = _nodes[index];
                if (node.ExpectedParent is not null && node.Parent is null)
                {
                    Report(node.TransformEntry ?? node.Entry, "The declared parent does not list this Transform in m_Children; " +
                        "the subtree is retained as a root in local coordinates.");
                }

                if (((index + 1) & 2047) == 0)
                {
                    ReportProgress(HierarchyBuildStage.ResolvingChildren, index + 1, total);
                }
            }

            ReportProgress(HierarchyBuildStage.ResolvingChildren, total, total);
        }

        private void BreakCycles()
        {
            var total = _nodes.Count;
            ReportProgress(HierarchyBuildStage.BreakingCycles, 0, total);
            var path = new List<Node>();
            for (var index = 0; index < total; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var node = _nodes[index];
                path.Clear();
                Node? current = node;
                while (current is not null && current.VisitState == 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    current.VisitState = 1;
                    path.Add(current);
                    current = current.Parent;
                }

                if (current is { VisitState: 1 })
                {
                    // One broken edge per cycle, choosing the first catalog node deterministically.
                    var root = current;
                    var inCycle = false;
                    foreach (var item in path)
                    {
                        inCycle |= ReferenceEquals(item, current);
                        if (inCycle && item.Ordinal < root.Ordinal)
                        {
                            root = item;
                        }
                    }

                    root.Parent?.Children.Remove(root);
                    root.Parent = null;
                    Report(root.TransformEntry ?? root.Entry, "A parent/child cycle was broken; the first catalog node is retained as a root in local coordinates.");
                }

                foreach (var item in path)
                {
                    item.VisitState = 2;
                }

                if (((index + 1) & 2047) == 0)
                {
                    ReportProgress(HierarchyBuildStage.BreakingCycles, index + 1, total);
                }
            }

            ReportProgress(HierarchyBuildStage.BreakingCycles, total, total);
        }

        private HierarchyPlan Freeze()
        {
            var roots = new List<HierarchyNode>();
            var stack = new Stack<(Node Node, bool Expanded)>();
            foreach (var root in _nodes)
            {
                if (root.Parent is not null)
                {
                    continue;
                }

                stack.Push((root, false));
                while (stack.TryPop(out var item))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!item.Expanded)
                    {
                        stack.Push((item.Node, true));
                        for (var i = item.Node.Children.Count - 1; i >= 0; i--)
                        {
                            stack.Push((item.Node.Children[i], false));
                        }

                        continue;
                    }

                    var children = new HierarchyNode[item.Node.Children.Count];
                    for (var i = 0; i < children.Length; i++)
                    {
                        children[i] = item.Node.Children[i].Output
                            ?? throw new InvalidOperationException("Hierarchy child was not finalized.");
                    }

                    item.Node.Output = new HierarchyNode(
                        item.Node.Entry.PathId, item.Node.GameObject.Name, item.Node.Transform,
                        Array.AsReadOnly(children))
                    {
                        Entry = item.Node.Entry,
                        GameObject = item.Node.GameObject,
                        MeshFilter = item.Node.MeshFilter,
                        MeshRenderer = item.Node.MeshRenderer,
                        TransformEntry = item.Node.TransformEntry,
                        MeshFilterEntry = item.Node.MeshFilterEntry,
                        MeshRendererEntry = item.Node.MeshRendererEntry,
                        SkinnedMeshRendererEntry = item.Node.SkinnedMeshRendererEntry,
                        SkinnedMeshRenderer = item.Node.SkinnedMeshRenderer,
                    };
                }

                roots.Add(root.Output ?? throw new InvalidOperationException("Hierarchy root was not finalized."));
            }

            return new HierarchyPlan(roots.AsReadOnly(), _nodes.Count, _failures);
        }

        private void Report(
            AssetEntry entry, string message, DiagnosticSeverity severity = DiagnosticSeverity.Warning,
            Exception? exception = null)
            => diagnostics?.Add(new Diagnostic(severity, message, entry.File.DisplayPath,
                entry.Info.DataOffset, entry.PathId, exception));

        private void ReportProgress(HierarchyBuildStage stage, int completed, int total, string? item = null)
        {
            if (progress is null)
            {
                return;
            }

            // Parallel ranges finish continuously. Throttle intermediate read observations so a
            // fast worker cannot flood the host's UI queue; stage boundaries and the final count
            // always pass through. This is a display cadence, not a work/object limit.
            if (stage == HierarchyBuildStage.ReadingNodes && completed < total)
            {
                var now = Environment.TickCount64;
                var last = Volatile.Read(ref _lastReadProgress);
                if (now - last < 50) return;
                if (Interlocked.CompareExchange(ref _lastReadProgress, now, last) != last) return;
            }

            progress.Report(new(stage, completed, total, item));
        }

        /// <summary>Per-entry diagnostic buffer; merged in catalog order after parallel reads.</summary>
        private sealed class DiagnosticSink
        {
            public List<Diagnostic>? Items { get; private set; }

            public void Warning(AssetEntry entry, string message)
                => Add(entry, message, DiagnosticSeverity.Warning);

            public void Error(AssetEntry entry, string message)
                => Add(entry, message, DiagnosticSeverity.Error);

            public void Error(AssetEntry entry, Exception exception)
                => Add(entry, exception.Message, DiagnosticSeverity.Error, exception);

            /// <summary>Hands the buffered diagnostics to the caller and clears the sink for reuse.</summary>
            public List<Diagnostic>? Detach()
            {
                var items = Items;
                Items = null;
                return items;
            }

            private void Add(AssetEntry entry, string message, DiagnosticSeverity severity,
                Exception? exception = null)
                => (Items ??= []).Add(new Diagnostic(severity, message, entry.File.DisplayPath,
                    entry.Info.DataOffset, entry.PathId, exception));
        }

        private static bool Same(AssetEntry? left, AssetEntry right)
            => left is not null && ReferenceEquals(left.File, right.File) && left.PathId == right.PathId;

        private static bool IsReadFailure(Exception ex)
            => ex is InvalidDataException or IOException or NotSupportedException or ArgumentException or OverflowException;

        private sealed class Node(
            AssetEntry entry, GameObjectView gameObject, AssetEntry? transformEntry, TransformView? transform,
            MeshFilterView? meshFilter, MeshRendererView? meshRenderer)
        {
            public AssetEntry Entry { get; } = entry;
            public GameObjectView GameObject { get; } = gameObject;
            public AssetEntry? TransformEntry { get; } = transformEntry;
            public TransformView? Transform { get; } = transform;
            public MeshFilterView? MeshFilter { get; } = meshFilter;
            public MeshRendererView? MeshRenderer { get; } = meshRenderer;
            public AssetEntry? MeshFilterEntry { get; init; }
            public AssetEntry? MeshRendererEntry { get; init; }
            public AssetEntry? SkinnedMeshRendererEntry { get; init; }
            public SkinnedMeshRendererView? SkinnedMeshRenderer { get; init; }
            public int Ordinal { get; set; }
            public Node? ExpectedParent { get; set; }
            public Node? Parent { get; set; }
            public List<Node> Children { get; } = [];
            public byte VisitState { get; set; }
            public HierarchyNode? Output { get; set; }
        }
    }
}

