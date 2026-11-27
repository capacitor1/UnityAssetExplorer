using System.Collections.Concurrent;
using System.Diagnostics;
using UnityAssetExplorer.Core.Assets.Animation.AnimationClip;
using UnityAssetExplorer.Core.Assets.Common;
using UnityAssetExplorer.Core.Assets.Material;
using UnityAssetExplorer.Core.Assets.Mesh;
using UnityAssetExplorer.Core.Assets.Texture2D;
using UnityAssetExplorer.Core.Diagnostics;
using UnityAssetExplorer.Core.IO;
using UnityAssetExplorer.Core.IO.Cache;
using UnityAssetExplorer.Core.Session;

namespace UnityAssetExplorer.Core.Assets.GameObject;

/// <summary>
/// Batch-local coalescing cache. Small immutable intermediates stay resident; larger writes route
/// to disk. Neither backend uses global object arrays or limits the supported data size.
/// Concurrent consumers prepare each asset once, then share immutable random-access sources.
/// </summary>
public sealed partial class ModelExportResources : IDisposable
{
    private readonly ConcurrentDictionary<(AssetFile, long), Lazy<PreparedGltfGeometry?>> _meshes = [];
    private readonly ConcurrentDictionary<(AssetFile, long), Lazy<GltfMaterial>> _materials = [];
    private readonly ConcurrentDictionary<(AssetFile, long), Lazy<MaterialView>> _materialViews = [];
    private readonly ConcurrentDictionary<(AssetFile, long), Lazy<GltfImage?>> _images = [];
    private readonly ConcurrentDictionary<(string, GltfImage), Lazy<string>> _externalImages = [];
    private readonly ConcurrentDictionary<(AssetFile, long), Lazy<PreparedAnimationClip>> _clips = [];
    private readonly ConcurrentBag<IRandomAccessSource> _sources = [];
    private readonly Lock _disposeGate = new();
    private readonly Func<AssetEntry, AnimationBindingNames>? _names;
    private readonly IAclDecoder? _aclDecoder;
    private readonly SemaphoreSlim? _preparationGate;
    private volatile bool _disposed;
    private int _meshPreparations, _imagePreparations, _clipPreparations;
    private int _heavyActive, _peakHeavyActive;
    private long _meshTicks, _imageTicks, _clipTicks;

    public ModelExportResources(AssetCatalog catalog, TempCache cache, DiagnosticBag diagnostics,
        CancellationToken cancellationToken = default)
        : this(catalog, cache, diagnostics, null, null, null, cancellationToken) { }

    public ModelExportResources(AssetCatalog catalog, TempCache cache, DiagnosticBag diagnostics,
        int maxDegreeOfParallelism, IAclDecoder? aclDecoder = null,
        CancellationToken cancellationToken = default)
        : this(catalog, cache, diagnostics, null, maxDegreeOfParallelism, aclDecoder, cancellationToken) { }

    internal ModelExportResources(AssetCatalog catalog, TempCache cache, DiagnosticBag diagnostics,
        Func<AssetEntry, AnimationBindingNames>? names, int? maxDegreeOfParallelism,
        IAclDecoder? aclDecoder, CancellationToken cancellationToken)
    {
        Catalog = catalog; Cache = cache; Diagnostics = diagnostics; CancellationToken = cancellationToken; _names = names;
        _aclDecoder = aclDecoder;
        MaxDegreeOfParallelism = maxDegreeOfParallelism ?? Environment.ProcessorCount;
        if (MaxDegreeOfParallelism == 0 || MaxDegreeOfParallelism < -1)
            throw new ArgumentOutOfRangeException(nameof(maxDegreeOfParallelism));
        if (MaxDegreeOfParallelism > 0) _preparationGate = new(MaxDegreeOfParallelism, MaxDegreeOfParallelism);
    }
    public AssetCatalog Catalog { get; }
    public TempCache Cache { get; }
    public DiagnosticBag Diagnostics { get; }
    public CancellationToken CancellationToken { get; }
    public int MeshPreparations => _meshPreparations;
    public int ImagePreparations => _imagePreparations;
    public int ClipPreparations => _clipPreparations;
    public int MaxDegreeOfParallelism { get; }
    /// <summary>Measured concurrency of Mesh/PNG/Clip preparations across this whole batch.</summary>
    public int PeakConcurrentPreparations => Volatile.Read(ref _peakHeavyActive);
    /// <summary>Summed worker duration, not wall-clock time or a resource budget.</summary>
    public TimeSpan MeshPreparationTime => TimeSpan.FromSeconds(Interlocked.Read(ref _meshTicks) / (double)Stopwatch.Frequency);
    public TimeSpan ImagePreparationTime => TimeSpan.FromSeconds(Interlocked.Read(ref _imageTicks) / (double)Stopwatch.Frequency);
    public TimeSpan ClipPreparationTime => TimeSpan.FromSeconds(Interlocked.Read(ref _clipTicks) / (double)Stopwatch.Frequency);

    internal PreparedGltfGeometry? Geometry(AssetEntry entry)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        CancellationToken.ThrowIfCancellationRequested();
        return _meshes.GetOrAdd((entry.File, entry.PathId), _ => new(() => HeavyPreparation(() => PrepareGeometry(entry), PreparationKind.Mesh))).Value;
    }
    private PreparedGltfGeometry? PrepareGeometry(AssetEntry entry)
    {
        Interlocked.Increment(ref _meshPreparations);
        MeshView mesh;
        try { mesh = MeshView.ReadForModel(entry, CancellationToken); }
        catch (Exception ex) when (IsDeferredFailure(ex) || ex is FileNotFoundException)
        { Report(entry, ex.Message, ex); return null; }
        // Cache write/allocation/system errors are not swallowed as "no geometry".
        return GltfGeometryBuilder.Prepare(mesh, CreateDataWriter, CompleteData, CancellationToken);
    }

    internal GltfMaterial Material(AssetEntry entry)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        CancellationToken.ThrowIfCancellationRequested();
        return _materials.GetOrAdd((entry.File, entry.PathId), _ => new(() =>
        {
            var material = MaterialView(entry);
            var result = GltfMaterialBuilder.Build(material.Info, entry, this);
            using var json = CreateDataWriter("model-material");
            material.WriteJson(json);
            return result.WithUnityData(new(entry, CompleteData(json), entry.Open(), result.UnityTextures));
        })).Value;
    }

    private MaterialView MaterialView(AssetEntry entry)
        => _materialViews.GetOrAdd((entry.File, entry.PathId), _ => new(() => Assets.Material.MaterialView.Read(entry, CancellationToken))).Value;

    internal GltfImage? Image(AssetEntry entry)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        CancellationToken.ThrowIfCancellationRequested();
        return _images.GetOrAdd((entry.File, entry.PathId), _ => new(() => HeavyPreparation(() => PrepareImage(entry), PreparationKind.Image))).Value;
    }
    private GltfImage? PrepareImage(AssetEntry entry)
    {
        Interlocked.Increment(ref _imagePreparations);
        try
        {
            var texture = Texture2DView.Read(entry);
            if (texture.Info.Width <= 0 || texture.Info.Height <= 0)
            { Report(entry, "Texture has no pixels."); return null; }
            var pixels = texture.DecodeMip0();
            CancellationToken.ThrowIfCancellationRequested();
            using var stream = CreateDataWriter("model-image");
            PngWriter.Write(stream, pixels, texture.Info.Width, texture.Info.Height, CancellationToken);
            return new(texture.Info.Name, CompleteData(stream));
        }
        catch (Exception ex) when (IsDeferredFailure(ex) || ex is FileNotFoundException)
        { Report(entry, ex.Message, ex); return null; }
    }

    internal PreparedAnimationClip Clip(AssetEntry entry)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        CancellationToken.ThrowIfCancellationRequested();
        return _clips.GetOrAdd((entry.File, entry.PathId), _ => new(() => HeavyPreparation(() =>
        {
            Interlocked.Increment(ref _clipPreparations);
            var names = _names?.Invoke(entry) ?? new();
            var clip = PreparedAnimationClip.Prepare(entry, CreateDataWriter, CompleteData, names, _aclDecoder,
                warning: message => Report(entry, message), ct: CancellationToken);
            var unresolved = clip.Curves.Count(c => c.Metadata.Kind == AnimationCurveKind.Float && c.Metadata.Property is null &&
                names.Property(c.Metadata) is { } property &&
                (property.StartsWith("script_", StringComparison.Ordinal) || property.StartsWith("typetree_", StringComparison.Ordinal)));
            if (unresolved > 0) Report(entry, $"{unresolved} property names require missing layout/assembly metadata; ANIM retains numeric hashes and original Clip data is preserved.");
            return clip;
        }, PreparationKind.Clip))).Value;
    }

    /// <summary>
    /// Publishes one external image at most once per batch/output directory. Repeat references
    /// reuse the same URI without writing another temporary copy; cross-run reuse still goes
    /// through <see cref="ExportFileWriter"/>.
    /// </summary>
    internal string PublishExternalImage(string directory, GltfImage image, Func<string> publish)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        CancellationToken.ThrowIfCancellationRequested();
        return _externalImages.GetOrAdd((directory, image), _ => new(publish)).Value;
    }

    internal void Own(IRandomAccessSource source)
    {
        // A worker that finishes after Dispose must not leak its source past the teardown.
        lock (_disposeGate)
        {
            if (!_disposed)
            {
                _sources.Add(source);
                return;
            }
        }
        source.Dispose();
    }
    internal RoutedCacheStream CreateDataWriter(string prefix)
        => new(Cache, prefix, expectedLength: null, CancellationToken);
    internal IRandomAccessSource CompleteData(RoutedCacheStream writer)
    { var source = writer.Complete(); Own(source); return source; }
    internal void Report(AssetEntry entry, string message, Exception? exception = null)
        => Diagnostics.Add(new(DiagnosticSeverity.Warning, message, entry.File.DisplayPath,
            entry.Info.DataOffset, entry.PathId, exception));
    public void Dispose()
    {
        List<IRandomAccessSource> owned;
        lock (_disposeGate)
        {
            if (_disposed) return;
            _disposed = true;
            owned = [.. _sources];
            _sources.Clear();
        }
        foreach (var source in owned) source.Dispose();
        _preparationGate?.Dispose();
        _meshes.Clear(); _images.Clear(); _externalImages.Clear(); _materials.Clear();
        _materialViews.Clear(); _clips.Clear();
    }
}

