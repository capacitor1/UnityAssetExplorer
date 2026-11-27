using UnityAssetExplorer.Core.Diagnostics;

namespace UnityAssetExplorer.Core.Session;

public sealed partial class AssetSession
{
    private AssetCatalog BuildCatalogCore(AssetFile[] files, int degree, DiagnosticBag diagnostics,
        IProgress<AssetLoadProgress>? progress, CancellationToken cancellationToken)
    {
        var catalog = new AssetCatalog(files, degree, _progressReporter, progress, cancellationToken,
            Plugin.InlineTextProviders);
        catalog.PopulateContainers(diagnostics, degree, _progressReporter, progress, cancellationToken);
        if (Plugin.CatalogEnrichers.Count == 0)
        {
            var empty = _progressReporter.Begin(progress, AssetLoadStage.EnrichingCatalog, 0, "catalog.enrichment");
            cancellationToken.ThrowIfCancellationRequested();
            empty.Finish();
        }
        foreach (var enricher in Plugin.CatalogEnrichers)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (enricher is IFileCatalogEnricher fileEnricher)
                ApplyFileEnricher(catalog, fileEnricher, degree, diagnostics, progress, cancellationToken);
            else
                ApplyCatalogEnricher(catalog, enricher, diagnostics, progress, cancellationToken);
            diagnostics.AddTrace(new(enricher.Name, Plugin.Id, catalog.Count, catalog.Count, Detail: "catalog metadata enrichment"));
        }
        cancellationToken.ThrowIfCancellationRequested();
        return catalog;
    }

    private void ApplyFileEnricher(AssetCatalog catalog, IFileCatalogEnricher enricher, int degree,
        DiagnosticBag diagnostics, IProgress<AssetLoadProgress>? progress, CancellationToken cancellationToken)
    {
        var results = new CatalogFileEnrichment[catalog.Files.Count];
        var phase = _progressReporter.Begin(progress, AssetLoadStage.EnrichingCatalog, results.Length, enricher.Name);
        Parallel.For(0, results.Length, new ParallelOptions
        {
            MaxDegreeOfParallelism = degree,
            CancellationToken = cancellationToken,
        }, i =>
        {
            var file = catalog.Files[i];
            try
            {
                var result = enricher.ReadFile(catalog, file, cancellationToken);
                ValidateEnrichment(catalog, result, cancellationToken);
                results[i] = result;
            }
            catch (Exception ex) when (IsInputFailure(ex))
            {
                results[i] = new CatalogFileEnrichment([], [new(DiagnosticSeverity.Warning,
                    $"Catalog capability '{enricher.Name}' failed: {ex.Message}",
                    file.DisplayPath, Exception: ex)]);
            }
            phase.Complete(file.DisplayPath);
        });
        // All workers prepared data only. A later file's association always wins, independent of
        // task completion order, and malformed file results cannot publish half a name map.
        foreach (var result in results)
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach (var diagnostic in result.Diagnostics) diagnostics.Add(diagnostic);
            foreach (var name in result.Names)
            {
                cancellationToken.ThrowIfCancellationRequested();
                catalog.SetAssetName(name.Entry, name.Name);
            }
        }
        cancellationToken.ThrowIfCancellationRequested();
        phase.Finish();
    }

    private static void ValidateEnrichment(AssetCatalog catalog, CatalogFileEnrichment result,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(result.Names);
        ArgumentNullException.ThrowIfNull(result.Diagnostics);
        foreach (var name in result.Names)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ArgumentNullException.ThrowIfNull(name.Entry);
            ArgumentNullException.ThrowIfNull(name.Name);
            if (!ReferenceEquals(catalog.Find(name.Entry.PathId, name.Entry.File), name.Entry))
                throw new ArgumentException("An enrichment name refers to an entry outside this catalog.", nameof(result));
        }
    }

    private void ApplyCatalogEnricher(AssetCatalog catalog, ICatalogEnricher enricher,
        DiagnosticBag diagnostics, IProgress<AssetLoadProgress>? progress, CancellationToken cancellationToken)
    {
        // Non-file extensions retain their original serial contract, but their work is observable
        // as an explicit named phase instead of silently reading cache after reference resolution.
        var phase = _progressReporter.Begin(progress, AssetLoadStage.EnrichingCatalog, 1, enricher.Name);
        try
        {
            enricher.Apply(catalog, diagnostics, cancellationToken);
        }
        catch (Exception ex) when (IsInputFailure(ex))
        {
            diagnostics.Add(new(DiagnosticSeverity.Warning, $"Catalog capability '{enricher.Name}' failed: {ex.Message}", Exception: ex));
        }
        cancellationToken.ThrowIfCancellationRequested();
        phase.Complete(enricher.Name);
        phase.Finish();
    }
}
