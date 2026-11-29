using System.Collections.Concurrent;
using UnityAssetExplorer.Core.Assets.Texture2D;
using UnityAssetExplorer.Core.Diagnostics;
using UnityAssetExplorer.Core.Games;
using UnityAssetExplorer.Core.Games.Standard;
using UnityAssetExplorer.Core.IO.Cache;
using UnityAssetExplorer.Core.Plugins;

namespace UnityAssetExplorer.Core.Session;

/// <summary>Owns sources, ordered plugin capabilities, indexes and temporary data for one session.</summary>
public sealed partial class AssetSession : IDisposable, IAsyncDisposable
{
    private readonly List<IDisposable> _owned = [];
    private readonly ConcurrentDictionary<string, string> _inputPathsByName = new(StringComparer.OrdinalIgnoreCase);
    private FileSnapshot _files = FileSnapshot.Empty;
    private readonly DiagnosticBag _diagnostics = new();
    private readonly Lock _ownershipGate = new();
    private readonly AssetLoadProgressReporter _progressReporter = new();
    private readonly CancellationTokenSource _lifetimeCancellation = new();
    private readonly TaskCompletionSource _disposeCompletion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly AssetTypePluginRegistry _typePlugins;
    private readonly UnityAssetExplorer.Core.Formats.TypeTree.TypeTreeCache _typeTreeCache = new();
    private readonly string? _unityVersionOverride;
    private volatile bool _disposed;
    private bool _operationRunning;
    private bool _disposeCancellationSent;
    private bool _cleanupStarted;

    private AssetSession(CacheOptions? cacheOptions, GamePlugin? plugin, TextureDecodingOptions? textureDecoding,
        string? unityVersionOverride)
    {
        Cache = new TempCache(cacheOptions);
        Plugin = plugin ?? UnityStandardPlugin.Instance;
        TextureDecoding = textureDecoding ?? new TextureDecodingOptions();
        _unityVersionOverride = string.IsNullOrWhiteSpace(unityVersionOverride)
            ? null
            : unityVersionOverride.Trim();
        _typePlugins = new AssetTypePluginRegistry(Plugin.TypePlugins);
    }

    public TempCache Cache { get; }
    public GamePlugin Plugin { get; }
    public TextureDecodingOptions TextureDecoding { get; }

    /// <summary>
    /// Host-selected Unity version applied to every SerializedFile in this session, or null to use
    /// each file's own version. A plugin's <see cref="GamePlugin.FixedUnityVersion"/> always wins.
    /// </summary>
    public string? UnityVersionOverride => _unityVersionOverride;
    public DiagnosticBag Diagnostics => _diagnostics;
    public IReadOnlyList<AssetFile> Files => Volatile.Read(ref _files).View;
    public IReadOnlyList<TraceEvent> Trace => _diagnostics.Trace;

    public static AssetSession Create(CacheOptions? cacheOptions = null, GamePlugin? plugin = null,
        TextureDecodingOptions? textureDecoding = null, string? unityVersionOverride = null)
        => new(cacheOptions, plugin, textureDecoding, unityVersionOverride);

    /// <summary>Transfers ownership of a host-created provider to this session. Disposal occurs after indexed data.</summary>
    public void AddOwnedResource(IDisposable resource)
    {
        ArgumentNullException.ThrowIfNull(resource); Own(resource);
    }

    public IReadOnlyList<AssetFile> Open(string path, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        using var operation = BeginOperation(cancellationToken);
        using var pending = PrepareFiles([path], 1, null, throwRootOpenFailure: true, cancellationToken: operation.Token);
        CommitFiles(pending, null, operation.Token);
        return pending.Snapshot.View;
    }

    /// <summary>
    /// Opens independent root files with bounded parallelism, then publishes files/ownership in
    /// request order. Root failures are isolated; cancellation discards this entire pending batch.
    /// This synchronous API belongs on a host worker, not a GUI thread.
    /// </summary>
    public IReadOnlyList<AssetFile> OpenFiles(IReadOnlyList<string> paths, int? maxDegreeOfParallelism = null,
        IProgress<AssetLoadProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        var degree = ResolveDegree(maxDegreeOfParallelism);
        using var operation = BeginOperation(cancellationToken);
        using var pending = PrepareFiles(paths, degree, progress, throwRootOpenFailure: false, cancellationToken: operation.Token);
        CommitFiles(pending, null, operation.Token);
        return pending.Snapshot.View;
    }

    /// <summary>
    /// Prepares root files and a lightweight catalog as one transaction. Files from this batch
    /// become session-owned only after catalog/enrichment succeeds; existing files are retained.
    /// </summary>
    public AssetCatalog LoadFiles(IReadOnlyList<string> paths, int? maxDegreeOfParallelism = null,
        IProgress<AssetLoadProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        var degree = ResolveDegree(maxDegreeOfParallelism);
        using var operation = BeginOperation(cancellationToken);
        using var pending = PrepareFiles(paths, degree, progress, throwRootOpenFailure: false, cancellationToken: operation.Token);
        var diagnostics = new DiagnosticBag();
        var catalog = BuildCatalogCore(pending.Snapshot.Items, degree, diagnostics, progress, operation.Token);
        CommitFiles(pending, diagnostics, operation.Token);
        return catalog;
    }

    public AssetCatalog BuildCatalog(CancellationToken cancellationToken = default)
        => BuildCatalog(Environment.ProcessorCount, null, cancellationToken);

    public AssetCatalog BuildCatalog(IProgress<AssetLoadProgress>? progress,
        CancellationToken cancellationToken = default)
        => BuildCatalog(Environment.ProcessorCount, progress, cancellationToken);

    /// <summary>Indexes independent files and resolves lightweight metadata with the requested TPL degree.</summary>
    public AssetCatalog BuildCatalog(int maxDegreeOfParallelism, IProgress<AssetLoadProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxDegreeOfParallelism);
        using var operation = BeginOperation(cancellationToken);
        var diagnostics = new DiagnosticBag();
        var catalog = BuildCatalogCore(Volatile.Read(ref _files).Items, maxDegreeOfParallelism,
            diagnostics, progress, operation.Token);
        lock (_ownershipGate)
        {
            ThrowIfOperationCanceled(operation.Token);
            MergeTrace(diagnostics);
        }
        return catalog;
    }

    public InspectReport Inspect()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var indexedFiles = Volatile.Read(ref _files).Items;
        var files = new InspectFileSummary[indexedFiles.Length];
        var byType = new Dictionary<int, (string TypeName, int Count)>();
        for (var i = 0; i < indexedFiles.Length; i++)
        {
            var file = indexedFiles[i];
            files[i] = new(file.DisplayPath, file.ContainerPath, file.UnityVersion, file.TargetPlatform,
                file.Index.EnableTypeTree, file.Index.Objects.Count, file.Index.Externals.Count, file.Index.RawTargetPlatform);
            foreach (var info in file.Index.Objects)
            {
                if (byType.TryGetValue(info.ClassId, out var summary))
                    byType[info.ClassId] = (summary.TypeName, checked(summary.Count + 1));
                else
                    byType.Add(info.ClassId, (info.TypeName, 1));
            }
        }
        var types = new InspectTypeSummary[byType.Count];
        var typeIndex = 0;
        foreach (var pair in byType) types[typeIndex++] = new(pair.Key, pair.Value.TypeName, pair.Value.Count);
        Array.Sort(types, static (a, b) =>
        {
            var count = b.Count.CompareTo(a.Count);
            if (count != 0) return count;
            var name = StringComparer.OrdinalIgnoreCase.Compare(a.TypeName, b.TypeName);
            return name != 0 ? name : a.ClassId.CompareTo(b.ClassId);
        });
        return new(files, types, _diagnostics.Snapshot(), Plugin.Id, Trace);
    }

    private static int ResolveDegree(int? maxDegreeOfParallelism)
    {
        var degree = maxDegreeOfParallelism ?? Environment.ProcessorCount;
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(degree);
        return degree;
    }

    /// <summary>
    /// Moves findings and trace of one load phase into the session timeline. Both live on the same
    /// bag, so one merge keeps the sequence numbers in one namespace; the copy avoids the
    /// intermediate array the old gap-free snapshot/append loop allocated.
    /// </summary>
    private void MergeTrace(DiagnosticBag diagnostics) => _diagnostics.MergeFrom(diagnostics);
}
