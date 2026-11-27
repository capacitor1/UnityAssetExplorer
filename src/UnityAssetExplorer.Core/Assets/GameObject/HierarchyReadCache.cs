using System.Collections.Concurrent;
using UnityAssetExplorer.Core.Assets.MeshFilter;
using UnityAssetExplorer.Core.Assets.MeshRenderer;
using UnityAssetExplorer.Core.Assets.SkinnedMeshRenderer;
using UnityAssetExplorer.Core.Session;

namespace UnityAssetExplorer.Core.Assets.GameObject;

/// <summary>Batch-local object reads; only requested dependencies are hydrated, including failures.</summary>
internal sealed class HierarchyReadCache(AssetCatalog catalog, CancellationToken cancellationToken)
{
    private readonly ConcurrentDictionary<AssetEntry, Lazy<object>> _objects = [];
    private readonly ConcurrentDictionary<AssetFile, Lazy<HashSet<long>>> _duplicates = [];
    private int _gameObjectReads, _transformReads, _rendererReads;
    public int GameObjectReads => Volatile.Read(ref _gameObjectReads);
    public int TransformReads => Volatile.Read(ref _transformReads);
    public int RendererReads => Volatile.Read(ref _rendererReads);

    public void ValidateIdentity(AssetEntry entry)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!ReferenceEquals(catalog.Find(entry.PathId, entry.File), entry))
            throw new InvalidDataException("Object identity is not the unique entry in the loaded catalog.");
        var duplicates = _duplicates.GetOrAdd(entry.File, file => new(() => DuplicateIds(file))).Value;
        if (duplicates.Contains(entry.PathId))
            throw new InvalidDataException($"Duplicate object pathId {entry.PathId} in the same file is ambiguous.");
    }

    public GameObjectView GameObject(AssetEntry entry) => Read(entry, () =>
    { Interlocked.Increment(ref _gameObjectReads); return GameObjectView.Read(entry, cancellationToken); });
    public TransformView Transform(AssetEntry entry) => Read(entry, () =>
    { Interlocked.Increment(ref _transformReads); return TransformView.Read(entry, cancellationToken); });
    public MeshFilterView MeshFilter(AssetEntry entry) => Read(entry, () =>
    { Interlocked.Increment(ref _rendererReads); return MeshFilterView.Read(entry, cancellationToken); });
    public MeshRendererView MeshRenderer(AssetEntry entry) => Read(entry, () =>
    { Interlocked.Increment(ref _rendererReads); return MeshRendererView.Read(entry, cancellationToken); });
    public SkinnedMeshRendererView Skin(AssetEntry entry) => Read(entry, () =>
    { Interlocked.Increment(ref _rendererReads); return SkinnedMeshRendererView.Read(entry, cancellationToken); });

    private T Read<T>(AssetEntry entry, Func<T> read) where T : class
    {
        cancellationToken.ThrowIfCancellationRequested();
        return (T)_objects.GetOrAdd(entry, _ => new(() => { ValidateIdentity(entry); return read(); })).Value;
    }

    private HashSet<long> DuplicateIds(AssetFile file)
    {
        // Metadata only, and only for a file actually reached by this request. The catalog's
        // first-match lookup cannot by itself prove a malformed duplicate identity is unique.
        var seen = new HashSet<long>();
        var duplicates = new HashSet<long>();
        foreach (var info in file.Index.Objects)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!seen.Add(info.PathId)) duplicates.Add(info.PathId);
        }
        return duplicates;
    }
}
