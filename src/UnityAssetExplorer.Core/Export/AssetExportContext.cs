using System.Globalization;
using System.Collections.Concurrent;
using UnityAssetExplorer.Core.Assets.Common;
using UnityAssetExplorer.Core.Assets.Common.Managed;
using UnityAssetExplorer.Core.Assets.Animation.Animator;
using UnityAssetExplorer.Core.Assets.GameObject;
using UnityAssetExplorer.Core.Assets.MonoBehaviour;
using UnityAssetExplorer.Core.Assets.SpriteAtlas;
using UnityAssetExplorer.Core.Diagnostics;
using UnityAssetExplorer.Core.IO.Cache;
using UnityAssetExplorer.Core.Session;

namespace UnityAssetExplorer.Core.Export;

/// <summary>
/// Per-run state shared by exporters: catalog lookups, path decisions and the file writer.
/// Thread-safe by construction (the writer and the diagnostic bag serialize their own work).
/// </summary>
public sealed class AssetExportContext : IDisposable
{
    private readonly Lock _assemblyGate = new();
    private readonly Lock _layoutGate = new();
    private readonly Lock _hierarchyGate = new();
    private readonly Lock _modelGate = new();
    private readonly Lock _animationGate = new();
    private readonly Lock _spriteGate = new();
    // IAssetExporter is synchronous. This per-run (not static) binding also supports repeated
    // occurrences of the same entry in a batch without keying publication order by asset identity.
    private readonly ThreadLocal<int> _exportIndex = new(static () => -1);
    private ExportCommitPlan? _commitPlan;
    private HierarchyPlan? _hierarchy;
    private AnimatorExportPlan? _animations;
    private IReadOnlyList<AssetEntry>? _animatorScope;
    private ModelExportResources? _models;
    private TempCache? _ownedModelCache;
    private readonly Dictionary<string, ManagedAssemblyCatalog?> _assemblies = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<ManagedAssemblyCatalog, ManagedLayoutResolver> _layoutResolvers = [];
    private readonly ConcurrentDictionary<AssetEntry, Lazy<SpriteAtlasView>> _spriteAtlases = [];
    private SpriteAtlasPlan? _spriteAtlasPlan;
    private bool _disposed;

    public AssetExportContext(
        AssetCatalog catalog,
        ExportOptions options,
        ExportFileWriter writer,
        DiagnosticBag diagnostics,
        TempCache? cache = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(diagnostics);

        Catalog = catalog;
        Options = options;
        Writer = writer;
        Diagnostics = diagnostics;
        Cache = cache;
        CancellationToken = cancellationToken;
    }

    public AssetCatalog Catalog { get; }

    public ExportOptions Options { get; }

    public ExportFileWriter Writer { get; }

    public DiagnosticBag Diagnostics { get; }

    public TempCache? Cache { get; }

    public CancellationToken CancellationToken { get; }

    /// <summary>Builds a hierarchy plan once, only when a GameObject export explicitly needs it.</summary>
    public HierarchyPlan GetHierarchy()
    {
        lock (_hierarchyGate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _hierarchy ??= SceneHierarchy.BuildPlan(Catalog, Options.MaxDegreeOfParallelism,
                progress: null, Diagnostics, cancellationToken: CancellationToken);
        }
    }

    public AnimatorExportPlan GetAnimations()
    {
        lock (_animationGate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _animations ??= new AnimatorExportPlan(Catalog, null, Diagnostics, _animatorScope, CancellationToken, Options);
        }
    }

    public ModelExportResources GetModelResources()
    {
        lock (_modelGate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var cache = Cache ?? (_ownedModelCache ??= new TempCache(Options.Cache));
            return _models ??= new ModelExportResources(Catalog, cache, Diagnostics,
                entry => GetAnimations().NamesForClip(entry), Options.MaxDegreeOfParallelism, Options.AclDecoder,
                CancellationToken);
        }
    }

    /// <summary>
    /// Lazily opens the <c>Managed</c> folder explicitly selected by the user, caching success and
    /// failure for this batch. UAE never discovers assemblies from the input's location.
    /// </summary>
    public ManagedAssemblyCatalog? GetAssemblies()
        => GetAssemblies(CancellationToken);

    /// <summary>A preview may share metadata preparation while retaining its own cancellation token.</summary>
    public ManagedAssemblyCatalog? GetAssemblies(CancellationToken cancellationToken)
    {
        lock (_assemblyGate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            cancellationToken.ThrowIfCancellationRequested();
            var directory = ManagedAssemblyDirectory.ResolveSelected(Options.AssemblyDirectory);
            if (directory is null) return null;
            directory = Path.GetFullPath(directory);
            if (!_assemblies.TryGetValue(directory, out var assemblies))
            {
                assemblies = ManagedAssemblyCatalog.TryOpen(directory, Diagnostics, cancellationToken);
                _assemblies.Add(directory, assemblies);
            }
            return assemblies;
        }
    }

    /// <summary>
    /// Layout resolver for the same assembly catalog as <see cref="GetAssemblies"/>. Cached per
    /// catalog so MonoScript source decompilation and MonoBehaviour layout share one open folder.
    /// </summary>
    public ManagedLayoutResolver? GetLayouts()
        => GetLayouts(CancellationToken);

    public ManagedLayoutResolver? GetLayouts(CancellationToken cancellationToken)
    {
        var assemblies = GetAssemblies(cancellationToken);
        if (assemblies is null) return null;
        lock (_layoutGate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            cancellationToken.ThrowIfCancellationRequested();
            if (!_layoutResolvers.TryGetValue(assemblies, out var resolver))
            {
                _layoutResolvers.Add(assemblies, resolver = new ManagedLayoutResolver(assemblies));
            }
            return resolver;
        }
    }

    /// <summary>Reads each referenced SpriteAtlas once per batch, including cached parse failures.</summary>
    public SpriteAtlasView GetSpriteAtlas(AssetEntry entry)
        => GetSpriteAtlas(entry, CancellationToken);

    public SpriteAtlasView GetSpriteAtlas(AssetEntry entry, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ObjectDisposedException.ThrowIf(_disposed, this);
        cancellationToken.ThrowIfCancellationRequested();
        var pending = _spriteAtlases.GetOrAdd(entry,
            value => new Lazy<SpriteAtlasView>(() => SpriteAtlasView.Read(value, cancellationToken)));
        try { return pending.Value; }
        catch (OperationCanceledException)
        {
            // Cancellation is request-specific, not a corrupt-asset negative cache entry.
            _spriteAtlases.TryRemove(new KeyValuePair<AssetEntry, Lazy<SpriteAtlasView>>(entry, pending));
            throw;
        }
    }

    /// <summary>Recovers null Sprite atlas pointers from the atlases' packed-sprite tables.</summary>
    public AssetEntry? FindSpriteAtlas(AssetEntry sprite)
        => FindSpriteAtlas(sprite, CancellationToken);

    public AssetEntry? FindSpriteAtlas(AssetEntry sprite, CancellationToken cancellationToken)
    {
        lock (_spriteGate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            cancellationToken.ThrowIfCancellationRequested();
            _spriteAtlasPlan ??= new SpriteAtlasPlan(Catalog, Diagnostics, cancellationToken);
            return _spriteAtlasPlan.Find(sprite, entry => GetSpriteAtlas(entry, cancellationToken));
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _hierarchy = null;
        // Serialize model resource teardown with the lazy initialization in GetModelResources,
        // so a worker that already passed the disposed check cannot rebuild on a disposed context.
        lock (_modelGate)
        {
            _models?.Dispose();
            _models = null;
            _ownedModelCache?.Dispose();
            _ownedModelCache = null;
        }
        _animations = null;
        _animatorScope = null;
        _exportIndex.Dispose();
        _commitPlan = null;
        foreach (var assemblies in _assemblies.Values) assemblies?.Dispose();
        _assemblies.Clear();
        _layoutResolvers.Clear();
        _spriteAtlases.Clear();
        _spriteAtlasPlan = null;
    }

    /// <summary>Resolves a texture/atlas pointer relative to the file that declared it.</summary>
    public AssetEntry? Resolve(PPtr pptr, AssetFile owner) => Catalog.Resolve(pptr, owner);

    /// <summary>
    /// Relative directory selected by <see cref="ExportOptions.Layout"/> for an asset group:
    /// the type folder, the declared container directory, the root input file name, or empty for
    /// <see cref="ExportLayout.Flat"/>.
    /// </summary>
    public string SuggestDirectory(AssetEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        switch (Options.Layout)
        {
            case ExportLayout.ByContainerPath:
                var directory = ResolveContainerDirectory(entry);
                return directory.Length > 0 ? directory : ExportPathPolicy.SanitizeSegment(entry.TypeName);
            case ExportLayout.BySourceFileName:
                return ExportPathPolicy.SanitizeSegment(entry.File.SourceFileName);
            case ExportLayout.Flat:
                return string.Empty;
            default:
                return ExportPathPolicy.SanitizeSegment(entry.TypeName);
        }
    }

    /// <summary>
    /// Sanitized, layout-independent file-name stem for an asset (no extension). Some assets
    /// already carry the extension in their name ("foo.atlas"), so it is not doubled.
    /// </summary>
    public static string SuggestAssetName(AssetEntry entry, string extension, string? assetName = null)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(extension);

        var name = assetName ?? entry.Name;
        if (string.IsNullOrWhiteSpace(name))
        {
            name = entry.PathId.ToString(CultureInfo.InvariantCulture);
        }

        if (extension.Length > 0 && name.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
        {
            name = name[..^extension.Length];
        }

        return ExportPathPolicy.SanitizeSegment(name);
    }

    /// <summary>Full output path for an asset, following <see cref="ExportOptions.Layout"/>.</summary>
    public string SuggestPath(AssetEntry entry, string extension, string? assetName = null)
        => ExportPathPolicy.Combine(Options.OutputDirectory,
            Path.Combine(SuggestDirectory(entry), SuggestAssetName(entry, extension, assetName) + extension));

    /// <summary>Writes one exported file with duplicate detection. See <see cref="ExportFileWriter"/>.</summary>
    public ExportWriteResult Write(AssetEntry entry, string extension, Action<string> writeContent, string? assetName = null)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(writeContent);

        return WriteToPath(SuggestPath(entry, extension, assetName), writeContent);
    }

    /// <summary>
    /// Writes one file at a path relative to the export root, still applying
    /// <see cref="ExportPathPolicy"/> and this batch's deterministic collision-group order.
    /// </summary>
    public ExportWriteResult WriteRelative(AssetEntry entry, string relativePath, Action<string> writeContent)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentException.ThrowIfNullOrWhiteSpace(relativePath);
        ArgumentNullException.ThrowIfNull(writeContent);

        return WriteToPath(ExportPathPolicy.Combine(Options.OutputDirectory, relativePath), writeContent);
    }

    private ExportWriteResult WriteToPath(string targetPath, Action<string> writeContent)
    {
        var index = _exportIndex.Value;
        var plan = _commitPlan;
        if (index >= 0 && plan is not null)
        {
            plan.ValidatePath(index, targetPath);
            plan.WaitBeforeWrite(index, CancellationToken);
        }
        return Writer.Write(targetPath, writeContent,
            index < 0 || plan is null ? null : () => plan.WaitForTurn(index, CancellationToken), CancellationToken);
    }

    internal void InitializeExportOrder(IReadOnlyList<ExportPathClaim>?[] paths)
        => _commitPlan = ExportCommitPlan.Create(paths, CancellationToken);

    /// <summary>
    /// Waits only for earlier requests sharing this request's output names. Multi-file exporters
    /// call this after preparing content, before publishing auxiliary files or shared image URIs.
    /// </summary>
    public void WaitForPublication()
    {
        CancellationToken.ThrowIfCancellationRequested();
        var index = _exportIndex.Value;
        if (index >= 0) _commitPlan?.WaitForTurn(index, CancellationToken);
    }

    /// <summary>Metadata-only request scope, fixed before parallel workers can prepare Clip names.</summary>
    internal void InitializeModelScope(IReadOnlyList<AssetEntry> entries)
        => _animatorScope = entries.Where(static entry => entry.ClassId == (int)Formats.SerializedFile.ClassId.Animator).ToArray();

    internal void BeginExport(int index) => _exportIndex.Value = index;

    internal void EndExport(int index)
    {
        _commitPlan?.Complete(index);
        _exportIndex.Value = -1;
    }

    private string ResolveContainerDirectory(AssetEntry entry)
    {
        var container = Catalog.GetContainerPath(entry);
        if (string.IsNullOrWhiteSpace(container))
        {
            container = entry.File.ContainerPath;
        }

        if (string.IsNullOrWhiteSpace(container))
        {
            return string.Empty;
        }

        var normalized = container.Replace('\\', '/');
        var lastSlash = normalized.LastIndexOf('/');
        var leaf = lastSlash < 0 ? normalized : normalized[(lastSlash + 1)..];

        // Bundle node paths are often just "CAB-<hash>"; those are not readable asset paths.
        if (leaf.StartsWith("CAB-", StringComparison.OrdinalIgnoreCase))
        {
            return string.Empty;
        }

        if (Path.HasExtension(leaf))
        {
            var directory = lastSlash < 0 ? string.Empty : normalized[..lastSlash];
            return ExportPathPolicy.SanitizeDirectory(directory);
        }

        return ExportPathPolicy.SanitizeDirectory(normalized);
    }
}
