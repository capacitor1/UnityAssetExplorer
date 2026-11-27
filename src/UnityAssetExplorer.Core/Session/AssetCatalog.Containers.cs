using UnityAssetExplorer.Core.Assets.AssetBundle;
using UnityAssetExplorer.Core.Diagnostics;
using UnityAssetExplorer.Core.Formats.SerializedFile;
using UnityAssetExplorer.Core.IO.Buffers;

namespace UnityAssetExplorer.Core.Session;

public sealed partial class AssetCatalog
{
    /// <summary>Only lightweight AssetBundle metadata is read; unrelated resources remain lazy.</summary>
    internal void PopulateContainers(DiagnosticBag diagnostics, CancellationToken cancellationToken = default)
        => PopulateContainers(diagnostics, null, cancellationToken);

    internal void PopulateContainers(DiagnosticBag diagnostics, IProgress<AssetLoadProgress>? progress,
        CancellationToken cancellationToken = default)
        => PopulateContainers(diagnostics, Environment.ProcessorCount, new AssetLoadProgressReporter(), progress, cancellationToken);

    internal void PopulateContainers(DiagnosticBag diagnostics, int maxDegreeOfParallelism,
        AssetLoadProgressReporter reporter, IProgress<AssetLoadProgress>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(diagnostics);
        var results = new FileContainerMappings?[_files.Length];
        var phase = reporter.Begin(progress, AssetLoadStage.MappingContainers, _files.Length, "catalog.asset-bundle-containers");
        Parallel.For(0, _files.Length, new ParallelOptions
        {
            MaxDegreeOfParallelism = maxDegreeOfParallelism,
            CancellationToken = cancellationToken,
        }, i =>
        {
            results[i] = ReadContainerMappings(_fileIndexes[i], cancellationToken);
            phase.Complete(_files[i].DisplayPath);
        });
        foreach (var result in results)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (result is null) continue;
            foreach (var diagnostic in result.Diagnostics) diagnostics.Add(diagnostic);
            foreach (var item in result.Mappings)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var target = _byFile[item.Target.File];
                target.ContainerPaths ??= [];
                // Stable file -> bundle-object -> record order keeps the old last-declaration wins
                // semantics even when several workers map the same external target.
                target.ContainerPaths[item.Target.PathId] = item.Path;
            }
        }
        cancellationToken.ThrowIfCancellationRequested();
        phase.Finish();
    }

    private FileContainerMappings? ReadContainerMappings(FileIndex file, CancellationToken cancellationToken)
    {
        if (!file.ByClass.TryGetValue((int)ClassId.AssetBundle, out var bundles)) return null;
        var mappings = new List<ContainerMapping>();
        var diagnostics = new List<Diagnostic>();
        foreach (var bundle in bundles.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            AssetBundleView view;
            try
            {
                view = AssetBundleView.Read(bundle);
            }
            catch (Exception ex) when (ex is InvalidDataException or ArgumentException or
                IOException or NotSupportedException or OverflowException or UnauthorizedAccessException)
            {
                diagnostics.Add(new(DiagnosticSeverity.Warning, $"AssetBundle container could not be read: {ex.Message}", bundle.File.DisplayPath,
                    bundle.Info.DataOffset, bundle.PathId, ex));
                continue;
            }
            mappings.EnsureCapacity(ArrayCapacity.Length(checked((long)mappings.Count + view.Container.Count)));
            foreach (var item in view.Container)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var target = Resolve(item.Asset, bundle.File);
                if (target is not null) mappings.Add(new(target, item.Path));
            }
        }
        return new(mappings, diagnostics);
    }

    private readonly record struct ContainerMapping(AssetEntry Target, string Path);
    private sealed record FileContainerMappings(List<ContainerMapping> Mappings, List<Diagnostic> Diagnostics);
}
