using System.Collections.Concurrent;
using UnityAssetExplorer.Core.Assets.Animation.AnimationClip;
using UnityAssetExplorer.Core.Assets.Animation.AnimatorController;
using UnityAssetExplorer.Core.Assets.GameObject;
using UnityAssetExplorer.Core.Diagnostics;
using UnityAssetExplorer.Core.Export;
using UnityAssetExplorer.Core.Formats.SerializedFile;
using UnityAssetExplorer.Core.Session;

namespace UnityAssetExplorer.Core.Assets.Animation.Animator;

/// <summary>Batch-shared, request-scoped Animator ownership and lazy controller/clip/path indexes.</summary>
public sealed class AnimatorExportPlan
{
    private readonly AssetCatalog _catalog;
    private readonly DiagnosticBag _diagnostics;
    private readonly CancellationToken _ct;
    private readonly ConcurrentDictionary<(AssetFile, long), Lazy<Ownership>> _animators = [];
    private readonly ConcurrentDictionary<(AssetFile, long), Lazy<HierarchyPlan>> _hierarchies = [];
    private readonly HierarchyReadCache _reads;
    private readonly HierarchyPlan? _providedHierarchy;
    private readonly Lazy<HierarchyPlan> _forest;
    private readonly IReadOnlyList<AssetEntry>? _nameScope;
    private readonly ExportOptions? _nameOptions;
    private readonly ConcurrentDictionary<(AssetFile, long), Lazy<IReadOnlyList<AssetEntry>>> _controllers = [];
    private readonly ConcurrentDictionary<(AssetFile, long), Lazy<AnimatorControllerView>> _controllerData = [];
    private readonly ConcurrentDictionary<(AssetFile, long), Lazy<AnimatorOverrideControllerView>> _overrideData = [];
    private readonly ConcurrentDictionary<HierarchyNode, Lazy<HierarchyPathIndex>> _paths = new(ReferenceEqualityComparer.Instance);
    private readonly Lazy<Dictionary<(AssetFile, long), AnimationBindingNames>> _clipNames;
    /// <summary>Explicit full-forest access for callers that actually need it; model export uses GetHierarchy(entry).</summary>
    public HierarchyPlan Hierarchy => _forest.Value;
    private int _controllerReads, _animatorReads;
    public int ControllerReads => Volatile.Read(ref _controllerReads);
    public int AnimatorReads => Volatile.Read(ref _animatorReads);
    public int GameObjectReads => _reads.GameObjectReads;
    public int TransformReads => _reads.TransformReads;
    public int RendererReads => _reads.RendererReads;

    public AnimatorExportPlan(AssetCatalog catalog, DiagnosticBag diagnostics,
        CancellationToken cancellationToken = default)
        : this(catalog, null, diagnostics, null, cancellationToken) { }

    public AnimatorExportPlan(AssetCatalog catalog, HierarchyPlan hierarchy, DiagnosticBag diagnostics,
        CancellationToken cancellationToken = default)
        : this(catalog, hierarchy, diagnostics, null, cancellationToken) { }

    internal AnimatorExportPlan(AssetCatalog catalog, HierarchyPlan? hierarchy, DiagnosticBag diagnostics,
        IReadOnlyList<AssetEntry>? nameScope, CancellationToken cancellationToken, ExportOptions? nameOptions = null)
    {
        ArgumentNullException.ThrowIfNull(catalog); ArgumentNullException.ThrowIfNull(diagnostics);
        _catalog = catalog; _providedHierarchy = hierarchy; _diagnostics = diagnostics; _ct = cancellationToken;
        _reads = new(catalog, cancellationToken); _nameScope = nameScope;
        _nameOptions = nameOptions;
        _forest = new(() => hierarchy ?? SceneHierarchy.BuildPlan(catalog, diagnostics, cancellationToken));
        _clipNames = new(BuildClipNames);
    }

    public HierarchyNode GetNode(AssetEntry animator) => Get(animator).Node;
    public AnimatorView GetView(AssetEntry animator) => Get(animator).View;
    public HierarchyPlan GetHierarchy(AssetEntry animator) => Get(animator).Hierarchy;

    /// <summary>Resolves the Animator's Avatar from the loaded catalog; null for a null pointer or missing external file.</summary>
    public AssetEntry? ResolveAvatar(AssetEntry animator)
    {
        var view = Get(animator).View;
        return view.Avatar.IsNull ? null : _catalog.Resolve(view.Avatar, animator.File);
    }

    private Ownership Get(AssetEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        _ct.ThrowIfCancellationRequested();
        if (entry.ClassId != (int)ClassId.Animator || !ReferenceEquals(_catalog.Find(entry.PathId, entry.File), entry))
            throw new InvalidDataException("Selected object is not an Animator in the loaded catalog.");
        return _animators.GetOrAdd((entry.File, entry.PathId), _ => new(() => ReadOwnership(entry))).Value;
    }

    private Ownership ReadOwnership(AssetEntry entry)
    {
        try
        {
            _ct.ThrowIfCancellationRequested();
            _reads.ValidateIdentity(entry);
            Interlocked.Increment(ref _animatorReads);
            var view = AnimatorView.Read(entry, _ct);
            var owner = _catalog.Resolve(view.GameObject, entry.File);
            if (owner?.ClassId != (int)ClassId.GameObject)
                throw new InvalidDataException(view.GameObject.IsNull ? "Animator has no assigned GameObject." :
                    "Animator's GameObject is unavailable or has the wrong type.");
            var hierarchy = _providedHierarchy ?? _hierarchies.GetOrAdd((owner.File, owner.PathId),
                _ => new(() => SceneHierarchy.BuildScopedPlan(_catalog, owner, _reads, _diagnostics, _ct))).Value;
            var node = hierarchy.GetNode(owner);
            if (node is null) throw new InvalidDataException("Animator's GameObject is unavailable or corrupt: " + hierarchy.GetFailure(owner));
            var paired = false;
            foreach (var pointer in node.GameObject!.Components)
            {
                _ct.ThrowIfCancellationRequested();
                paired |= ReferenceEquals(_catalog.Resolve(pointer, owner.File), entry);
            }
            if (!paired) throw new InvalidDataException("Animator/GameObject ownership is not bidirectional.");
            return new(entry, view, node, hierarchy);
        }
        catch (Exception ex) when (ex is InvalidDataException or NotSupportedException or IOException or ArgumentException or OverflowException)
        {
            _diagnostics.Add(new(DiagnosticSeverity.Error, ex.Message,
                entry.File.DisplayPath, entry.Info.DataOffset, entry.PathId, ex));
            throw;
        }
    }
    internal HierarchyPathIndex Paths(AssetEntry animator)
    {
        var root = Get(animator).Node;
        return _paths.GetOrAdd(root, n => new(() => new(n, _ct))).Value;
    }
    public IReadOnlyList<AssetEntry> Clips(AssetEntry animator, ExportOptions options)
    {
        if (!options.BindAnimatorAnimationClips) return [];
        if (options.AnimatorAnimationClips.Count > 0)
            return Distinct(options.AnimatorAnimationClips);
        var view = Get(animator).View;
        if (view.Controller.IsNull) return [];
        var controller = _catalog.Resolve(view.Controller, animator.File)
            ?? throw new InvalidDataException("Animator controller is not in the loaded catalog.");
        return _controllers.GetOrAdd((controller.File, controller.PathId), _ => new(() => ReadControllerChain(controller))).Value;
    }
    internal AnimationBindingNames NamesForClip(AssetEntry clip)
        => _clipNames.Value.GetValueOrDefault((clip.File, clip.PathId)) ?? new();

    private Dictionary<(AssetFile, long), AnimationBindingNames> BuildClipNames()
    {
        var names = new Dictionary<(AssetFile, long), AnimationBindingNames>();
        // The export runner supplies request order before workers start. A direct caller uses only
        // already requested owners in a stable identity order. Reading a concurrent dictionary
        // while other workers mutate it yields a nondeterministic scope, so take a snapshot here.
        IReadOnlyList<AssetEntry> scope;
        if (_nameScope is { } provided)
        {
            scope = provided;
        }
        else
        {
            var owners = new List<AssetEntry>();
            foreach (var lazy in _animators.Values)
            {
                if (lazy.IsValueCreated) owners.Add(lazy.Value.Entry);
            }
            owners.Sort(static (left, right) =>
            {
                var byPath = string.CompareOrdinal(left.File.DisplayPath, right.File.DisplayPath);
                return byPath != 0 ? byPath : left.Info.DataOffset.CompareTo(right.Info.DataOffset);
            });
            scope = owners;
        }
        foreach (var entry in scope)
        {
            _ct.ThrowIfCancellationRequested();
            try
            {
                var animator = Get(entry);
                IReadOnlyList<AssetEntry> clips;
                if (_nameOptions?.AnimatorAnimationClips.Count > 0)
                    clips = Distinct(_nameOptions.AnimatorAnimationClips);
                else
                {
                    if (animator.View.Controller.IsNull) continue;
                    var controller = _catalog.Resolve(animator.View.Controller, animator.Entry.File);
                    if (controller is null) continue;
                    clips = _controllers.GetOrAdd((controller.File, controller.PathId), _ => new(() => ReadControllerChain(controller))).Value;
                }
                var paths = _paths.GetOrAdd(animator.Node, n => new(() => new(n, _ct))).Value.BindingNames;
                foreach (var clip in clips) names.TryAdd((clip.File, clip.PathId), paths);
            }
            catch (Exception ex) when (ex is InvalidDataException or NotSupportedException or IOException)
            {
                _diagnostics.Add(new(DiagnosticSeverity.Warning, ex.Message, entry.File.DisplayPath, entry.Info.DataOffset, entry.PathId, ex));
            }
        }
        return names;
    }

    private System.Collections.ObjectModel.ReadOnlyCollection<AssetEntry> ReadControllerChain(AssetEntry first)
    {
        var visited = new HashSet<(AssetFile, long)>();
        var overrides = new Stack<(AssetEntry Entry, AnimatorOverrideControllerView View)>();
        var current = first;
        while (current.ClassId == (int)ClassId.AnimatorOverrideController)
        {
            _ct.ThrowIfCancellationRequested();
            if (!visited.Add((current.File, current.PathId))) throw new InvalidDataException("Animator controller chain contains a cycle.");
            var target = current;
            var view = _overrideData.GetOrAdd((current.File, current.PathId), _ => new(() =>
            { Interlocked.Increment(ref _controllerReads); return AnimatorOverrideControllerView.Read(target, _ct); })).Value;
            overrides.Push((current, view));
            current = _catalog.Resolve(view.Controller, current.File)
                ?? throw new InvalidDataException("Base animator controller is unavailable.");
        }
        if (current.ClassId != (int)ClassId.AnimatorController || !visited.Add((current.File, current.PathId)))
            throw new InvalidDataException("Animator's controller has an invalid type or a cyclic reference.");
        var baseEntry = current;
        var controller = _controllerData.GetOrAdd((current.File, current.PathId), _ => new(() =>
        { Interlocked.Increment(ref _controllerReads); return AnimatorControllerView.Read(baseEntry, _ct); })).Value;
        var clips = new List<AssetEntry>();
        foreach (var pointer in controller.AnimationClips)
        {
            _ct.ThrowIfCancellationRequested();
            if (pointer.IsNull) continue;
            clips.Add(_catalog.Resolve(pointer, current.File) ?? throw new InvalidDataException("Controller clip is unavailable."));
        }
        while (overrides.TryPop(out var item))
        {
            var map = new Dictionary<(AssetFile, long), AssetEntry>();
            foreach (var pair in item.View.Clips)
            {
                _ct.ThrowIfCancellationRequested();
                if (pair.Override.IsNull) continue; // Null override means keep the original clip.
                var original = _catalog.Resolve(pair.Original, item.Entry.File)
                    ?? throw new InvalidDataException("Override original clip is unavailable.");
                var replacement = _catalog.Resolve(pair.Override, item.Entry.File)
                    ?? throw new InvalidDataException("Override replacement clip is unavailable.");
                if (!map.TryAdd((original.File, original.PathId), replacement))
                    throw new InvalidDataException("Animator controller overrides the same original clip twice.");
            }
            for (var i = 0; i < clips.Count; i++)
                if (map.TryGetValue((clips[i].File, clips[i].PathId), out var replacement)) clips[i] = replacement;
        }
        return Distinct(clips);
    }

    private System.Collections.ObjectModel.ReadOnlyCollection<AssetEntry> Distinct(IReadOnlyList<AssetEntry> entries)
    {
        var result = new List<AssetEntry>();
        var seen = new HashSet<(AssetFile, long)>();
        foreach (var entry in entries)
        {
            _ct.ThrowIfCancellationRequested();
            if (entry.ClassId != (int)ClassId.AnimationClip || !ReferenceEquals(_catalog.Find(entry.PathId, entry.File), entry))
                throw new InvalidDataException("Selected animation is not an AnimationClip in the loaded catalog.");
            if (seen.Add((entry.File, entry.PathId))) result.Add(entry);
        }
        return result.AsReadOnly();
    }

    private sealed record Ownership(AssetEntry Entry, AnimatorView View, HierarchyNode Node, HierarchyPlan Hierarchy);
}
