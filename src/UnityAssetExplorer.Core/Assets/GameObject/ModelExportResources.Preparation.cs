using System.Diagnostics;
using UnityAssetExplorer.Core.Assets.Common;
using UnityAssetExplorer.Core.Formats.SerializedFile;
using UnityAssetExplorer.Core.Session;

namespace UnityAssetExplorer.Core.Assets.GameObject;

public sealed partial class ModelExportResources
{
    /// <summary>
    /// Prepares only dependencies of the supplied subtree. Heavy work is shared and bounded
    /// across the batch; stable scene assembly runs afterwards in traversal/slot order.
    /// </summary>
    internal void PrepareScene(IReadOnlyList<HierarchyNode> nodes, CancellationToken cancellationToken)
    {
        var meshes = new List<AssetEntry>();
        var materials = new List<AssetEntry>();
        var images = new List<AssetEntry>();
        var seenMeshes = new HashSet<AssetEntry>();
        var seenMaterials = new HashSet<AssetEntry>();
        var seenImages = new HashSet<AssetEntry>();
        foreach (var node in nodes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (MeshEntry(node) is { } mesh && seenMeshes.Add(mesh)) meshes.Add(mesh);
        }
        PrepareMany(meshes, entry => _ = Geometry(entry), cancellationToken);
        foreach (var node in nodes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (MeshEntry(node) is not { } mesh) continue;
            try
            {
                if (Geometry(mesh) is not { SubMeshes.Count: > 0 } geometry) continue;
                node.SkinnedMeshRenderer?.ValidateBlendShapeWeights();
            }
            catch (Exception ex) when (IsDeferredFailure(ex)) { continue; }
            var renderer = node.SkinnedMeshRenderer?.Renderer ?? node.MeshRenderer?.Renderer;
            var owner = node.SkinnedMeshRendererEntry ?? node.MeshRendererEntry ?? node.Entry;
            if (renderer is null || owner is null) continue;
            foreach (var pointer in renderer.Materials)
            {
                var material = Catalog.Resolve(pointer, owner.File);
                if (material?.ClassId == (int)ClassId.Material && seenMaterials.Add(material)) materials.Add(material);
            }
        }
        PrepareMany(materials, entry => _ = MaterialView(entry), cancellationToken);
        foreach (var entry in materials)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                foreach (var texture in MaterialView(entry).Info.Textures)
                {
                    var image = Catalog.Resolve(texture.Texture, entry.File);
                    if (image?.ClassId == (int)ClassId.Texture2D && seenImages.Add(image)) images.Add(image);
                }
            }
            catch (Exception ex) when (IsDeferredFailure(ex)) { }
        }
        PrepareMany(images, entry => _ = Image(entry), cancellationToken);
        PrepareMany(materials, entry => _ = Material(entry), cancellationToken);

        AssetEntry? MeshEntry(HierarchyNode node)
        {
            if (node.SkinnedMeshRenderer is not null && node.MeshFilter is not null) return null;
            var owner = node.SkinnedMeshRendererEntry ?? node.MeshFilterEntry ?? node.Entry;
            var pointer = node.SkinnedMeshRenderer?.Mesh ?? node.MeshFilter?.Mesh;
            if (owner is null || pointer is null) return null;
            var entry = Catalog.Resolve(pointer.Value, owner.File);
            return entry?.ClassId == (int)ClassId.Mesh ? entry : null;
        }
    }

    internal void PrepareClips(IReadOnlyList<AssetEntry> clips, CancellationToken cancellationToken)
        => PrepareMany(clips, entry => _ = Clip(entry), cancellationToken);

    private void PrepareMany(IReadOnlyList<AssetEntry> entries, Action<AssetEntry> prepare, CancellationToken cancellationToken)
    {
        if (entries.Count == 0) return;
        Parallel.ForEach(entries, new ParallelOptions
        { MaxDegreeOfParallelism = MaxDegreeOfParallelism, CancellationToken = cancellationToken }, entry =>
        {
            try { prepare(entry); }
            // Retain the Lazy's precise negative result. Assembly then reports it against the
            // owning renderer/clip in deterministic traversal order, not as a worker AggregateException.
            catch (Exception ex) when (IsDeferredFailure(ex)) { }
        });
    }

    internal static bool IsDeferredFailure(Exception ex)
        => ex is InvalidDataException or NotSupportedException or IOException or UnauthorizedAccessException or
            ArgumentException or OverflowException or FormatException or EmptyAssetException;

    private T HeavyPreparation<T>(Func<T> prepare, PreparationKind kind)
    {
        CancellationToken.ThrowIfCancellationRequested();
        _preparationGate?.Wait(CancellationToken);
        var start = Stopwatch.GetTimestamp();
        var active = Interlocked.Increment(ref _heavyActive);
        var observed = Volatile.Read(ref _peakHeavyActive);
        while (active > observed)
        {
            var actual = Interlocked.CompareExchange(ref _peakHeavyActive, active, observed);
            if (actual == observed) break;
            observed = actual;
        }
        try { return prepare(); }
        finally
        {
            var ticks = Stopwatch.GetTimestamp() - start;
            switch (kind)
            {
                case PreparationKind.Mesh: Interlocked.Add(ref _meshTicks, ticks); break;
                case PreparationKind.Image: Interlocked.Add(ref _imageTicks, ticks); break;
                case PreparationKind.Clip: Interlocked.Add(ref _clipTicks, ticks); break;
            }
            Interlocked.Decrement(ref _heavyActive);
            _preparationGate?.Release();
        }
    }

    private enum PreparationKind { Mesh, Image, Clip }
}
