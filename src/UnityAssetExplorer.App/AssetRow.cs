using System.Collections.Concurrent;
using UnityAssetExplorer.Core.Assets.Animation.Animator;
using UnityAssetExplorer.Core.Assets.GameObject;
using UnityAssetExplorer.Core.Assets.MonoBehaviour;
using UnityAssetExplorer.Core.Assets.Shader;
using UnityAssetExplorer.Core.Diagnostics;
using UnityAssetExplorer.Core.Formats.SerializedFile;
using UnityAssetExplorer.Core.IO.Cache;
using UnityAssetExplorer.Core.Session;

namespace UnityAssetExplorer.App;

/// <summary>A display-only row. Every string is prepared on a worker; getters never touch a source.</summary>
internal sealed class AssetRow(AssetEntry entry, string name, string container, string typeName, int ordinal, bool isSupported)
{
    public AssetEntry Entry { get; } = entry;
    public string Name { get; } = name;
    public string Container { get; } = container;
    public int Ordinal { get; } = ordinal;
    public string TypeName { get; } = typeName;
    public int AssetClassId { get; } = entry.ClassId;
    public long PathId => Entry.PathId;
    public uint Size => Entry.Size;

    public bool IsSupported { get; } = isSupported;

    public AssetSearchCandidate ToSearchCandidate() => new(Name, TypeName, Container, PathId, Size);

    public static AssetRow[] CreateRows(AssetCatalog catalog, DiagnosticBag diagnostics, CancellationToken cancellationToken)
        => CreateRows(catalog, diagnostics, 1, null, cancellationToken);

    /// <summary>Prepares disjoint contiguous ranges on workers; result indices retain catalog order.</summary>
    public static AssetRow[] CreateRows(AssetCatalog catalog, DiagnosticBag diagnostics, int maxDegreeOfParallelism,
        IProgress<AssetLoadProgress>? progress, CancellationToken cancellationToken)
        => CreateRows(catalog, diagnostics, maxDegreeOfParallelism, progress, null, cancellationToken);

    /// <summary>Each worker range owns its optional VFS window; unscoped callers retain exact reads.</summary>
    public static AssetRow[] CreateRows(AssetCatalog catalog, DiagnosticBag diagnostics, int maxDegreeOfParallelism,
        IProgress<AssetLoadProgress>? progress, TempCache? readCache, CancellationToken cancellationToken,
        AssetTypeSupport? typeSupport = null)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(diagnostics);
        if (maxDegreeOfParallelism <= 0 && maxDegreeOfParallelism != -1)
            throw new ArgumentOutOfRangeException(nameof(maxDegreeOfParallelism));
        cancellationToken.ThrowIfCancellationRequested();
        var support = typeSupport ?? AssetTypeSupport.Default;
        var entries = catalog.Entries;
        var result = new AssetRow[entries.Count];
        progress?.Report(new(AssetLoadStage.ReadingAssetNames, 0, entries.Count));
        var completed = 0;
        void ReadRange(int start, int end)
        {
            // Bind inside the actual worker, not around Parallel.ForEach: buffers must never be
            // shared by inherited parallel children. A fixed read window is only an I/O strategy.
            using var window = readCache?.EnterReadWindow(64 << 10, cancellationToken);
            for (var i = start; i < end; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                result[i] = CreateRow(catalog, entries[i], i, diagnostics, support, cancellationToken);
            }
            var count = Interlocked.Add(ref completed, end - start);
            progress?.Report(new(AssetLoadStage.ReadingAssetNames, count, entries.Count, entries[end - 1].File.DisplayPath));
        }
        // Batch size is a scheduling/I/O locality strategy, never an object or input limit.
        const int batchSize = 256;
        if (maxDegreeOfParallelism == 1)
            for (var start = 0; start < result.Length;)
            {
                var end = start + Math.Min(batchSize, result.Length - start);
                ReadRange(start, end);
                start = end;
            }
        else if (result.Length != 0)
            Parallel.ForEach(Partitioner.Create(0, result.Length, batchSize),
                new ParallelOptions { MaxDegreeOfParallelism = maxDegreeOfParallelism, CancellationToken = cancellationToken },
                range => ReadRange(range.Item1, range.Item2));
        cancellationToken.ThrowIfCancellationRequested();
        progress?.Report(new(AssetLoadStage.ReadingAssetNames, entries.Count, entries.Count));
        return result;
    }

    private static AssetRow CreateRow(AssetCatalog catalog, AssetEntry entry, int ordinal, DiagnosticBag diagnostics, AssetTypeSupport typeSupport,
        CancellationToken cancellationToken)
    {
        var name = string.Empty;
        try
        {
            name = entry.GetName(cancellationToken);
            if (name.Length == 0)
                name = entry.ClassId switch
                {
                    (int)ClassId.GameObject => GameObjectView.ReadName(entry, cancellationToken),
                    (int)ClassId.MonoBehaviour => MonoBehaviourView.ReadName(entry, cancellationToken),
                    (int)ClassId.Animator => AnimatorName(catalog, entry, cancellationToken),
                    (int)ClassId.Shader => ShaderView.ReadName(entry, cancellationToken: cancellationToken),
                    _ => name,
                };
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
        {
            // One unreadable object must never abort the whole parallel name pass; isolation is
            // the documented contract and Parallel.ForEach would otherwise surface an aggregate.
            diagnostics.Add(new(DiagnosticSeverity.Warning,
                AppI18n.T("app.error.browserName", ex.Message),
                entry.File.DisplayPath, entry.Info.DataOffset, entry.PathId, ex));
        }
        return new(entry, name, catalog.GetContainerPath(entry) ?? entry.File.ContainerPath ?? string.Empty,
            entry.TypeName, ordinal, typeSupport.IsSupported(entry.ClassId));
    }
    private static string AnimatorName(AssetCatalog catalog, AssetEntry entry, CancellationToken cancellationToken)
    {
        var view = AnimatorView.Read(entry, cancellationToken);
        var owner = catalog.Resolve(view.GameObject, entry.File);
        return owner?.ClassId == (int)ClassId.GameObject ? GameObjectView.ReadName(owner, cancellationToken) : string.Empty;
    }
}

