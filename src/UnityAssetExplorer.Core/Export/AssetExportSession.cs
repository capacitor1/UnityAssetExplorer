using System.Collections.Concurrent;
using System.Diagnostics;
using UnityAssetExplorer.Core.Diagnostics;
using UnityAssetExplorer.Core.IO.Cache;
using UnityAssetExplorer.Core.Session;

namespace UnityAssetExplorer.Core.Export;

/// <summary>
/// Runs exporters over a catalog. Parallelism is bounded and results are returned in catalog
/// order, so two runs over the same input produce the same report.
/// </summary>
public sealed class AssetExportSession
{
    private readonly DiagnosticBag _diagnostics;

    public AssetExportSession(
        AssetCatalog catalog,
        ExportOptions options,
        AssetExporterRegistry? registry = null,
        DiagnosticBag? diagnostics = null)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(options);
        if (!Enum.IsDefined(options.Mode))
            throw new ArgumentOutOfRangeException(nameof(options), options.Mode, "Unknown export mode.");

        Catalog = catalog;
        Options = options;
        Registry = registry ?? AssetExporterRegistry.CreateDefault();
        _diagnostics = diagnostics ?? new DiagnosticBag();
    }

    public AssetCatalog Catalog { get; }

    public ExportOptions Options { get; }

    public AssetExporterRegistry Registry { get; }

    public ExportSummary Run(IEnumerable<AssetEntry>? entries = null, CancellationToken cancellationToken = default)
        => Run(entries, null, cancellationToken);

    public ExportSummary Run(IEnumerable<AssetEntry>? entries, IProgress<AssetExportProgress>? progress,
        CancellationToken cancellationToken = default)
    {
        var list = entries is null ? Catalog.Entries.ToArray() : entries.ToArray();
        var results = new ExportResult[list.Length];

        if (list.Length == 0)
        {
            progress?.Report(new(0, 0, null, "No assets to export."));
            return ExportSummary.Create(results);
        }

        var writer = new ExportFileWriter(Options.OutputDirectory);
        using var cache = new TempCache(Options.Cache);
        using var context = new AssetExportContext(Catalog, Options, writer, _diagnostics, cache, cancellationToken);
        context.InitializeModelScope(list);

        var parallelOptions = new ParallelOptions
        {
            MaxDegreeOfParallelism = Options.MaxDegreeOfParallelism,
            CancellationToken = cancellationToken,
        };
        var exporters = new IAssetExporter[list.Length];
        var paths = new IReadOnlyList<ExportPathClaim>?[list.Length];
        var planned = 0;
        progress?.Report(new(0, list.Length, null, "Planning output names...") { Stage = AssetExportStage.Planning });
        Parallel.For(0, list.Length, parallelOptions, index =>
        {
            var entry = list[index];
            var exporter = FindExporter(entry);
            exporters[index] = exporter;
            try
            {
                if (exporter is IAssetExportPathProvider provider)
                {
                    var claims = provider.GetExportPaths(context, entry)
                        ?? throw new InvalidDataException("Exporter returned no output-path declaration.");
                    var normalized = new ExportPathClaim[claims.Count];
                    for (var slot = 0; slot < claims.Count; slot++)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        normalized[slot] = claims[slot] with
                        {
                            Path = ExportPathPolicy.Combine(Options.OutputDirectory, claims[slot].Path),
                        };
                    }
                    paths[index] = normalized;
                }
            }
            catch (Assets.Common.EmptyAssetException ex)
            {
                paths[index] = [];
                results[index] = ExportResult.Skip(entry, ex.Message);
            }
            catch (Exception ex) when (IsExportFailure(ex))
            {
                paths[index] = [];
                results[index] = ReportFailure(entry, ex);
            }
            var done = Interlocked.Increment(ref planned);
            progress?.Report(new(done, list.Length, entry, "Planning output names...") { Stage = AssetExportStage.Planning });
        });
        context.InitializeExportOrder(paths);

        var completed = 0;
        var nextLane = -1;
        long publishedBytes = 0;
        var exportWatch = Stopwatch.StartNew();
        progress?.Report(new(0, list.Length, null, "Exporting..."));

        Parallel.ForEach(
            // An ordered wait inside a buffered range partition can park workers on distant
            // indexes while one worker drains the earlier range. Admit consecutive requests.
            Partitioner.Create(Enumerable.Range(0, list.Length), EnumerablePartitionerOptions.NoBuffering),
            parallelOptions,
            () => cache.EnterWriteLane((int)((uint)Interlocked.Increment(ref nextLane) % (uint)cache.Options.WriteLaneCount)),
            (index, _, lane) =>
            {
                context.BeginExport(index);
                ExportResult? result;
                try
                {
                    if (results[index] is null) results[index] = ExportOne(context, list[index], exporters[index]);
                }
                finally
                {
                    context.EndExport(index);
                    result = results[index];
                    if (result is { Status: ExportStatus.Written })
                        Interlocked.Add(ref publishedBytes, result.Bytes);
                    var done = Interlocked.Increment(ref completed);
                    var declaredPath = paths[index] is { Count: > 0 } claims ? claims[0].Path : null;
                    progress?.Report(new(done, list.Length, list[index], "Exporting...")
                    {
                        Path = result?.Path ?? declaredPath,
                        BytesWritten = Volatile.Read(ref publishedBytes),
                        Elapsed = exportWatch.Elapsed,
                    });
                }
                return lane;
            },
            static lane => lane.Dispose());

        progress?.Report(new(list.Length, list.Length, null, "Export complete.")
        {
            BytesWritten = Volatile.Read(ref publishedBytes),
            Elapsed = exportWatch.Elapsed,
        });
        return ExportSummary.Create(results);
    }

    private IAssetExporter FindExporter(AssetEntry entry)
        => Options.Mode is ExportMode.Raw or ExportMode.Dump
            ? Registry.Find(entry.ClassId, Options.Mode)
            : Registry.FindRegistered(entry.ClassId) ?? entry.File.Exporters.FirstOrDefault(value => value.ClassId == entry.ClassId) ??
              Registry.Find(entry.ClassId);

    private ExportResult ExportOne(AssetExportContext context, AssetEntry entry, IAssetExporter exporter)
    {
        try
        {
            return exporter.Export(context, entry);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Assets.Common.EmptyAssetException ex)
        {
            return ExportResult.Skip(entry, ex.Message);
        }
        catch (Exception ex) when (IsExportFailure(ex))
        {
            return ReportFailure(entry, ex);
        }
    }

    private ExportResult ReportFailure(AssetEntry entry, Exception ex)
    {
        _diagnostics.Add(new Diagnostic(
            DiagnosticSeverity.Error,
            $"Exporting {entry} failed: {ex.Message}",
            entry.File.DisplayPath,
            entry.Info.DataOffset,
            entry.PathId,
            ex));
        return ExportResult.Fail(entry, ex.Message);
    }

    private static bool IsExportFailure(Exception ex)
        => ex is InvalidDataException or NotSupportedException or IOException or
            UnauthorizedAccessException or ArgumentException or EndOfStreamException or
            OverflowException or FormatException or BadImageFormatException or DllNotFoundException or
            EntryPointNotFoundException or Formats.TypeTree.TypeTreeLayoutMismatchException;
}
