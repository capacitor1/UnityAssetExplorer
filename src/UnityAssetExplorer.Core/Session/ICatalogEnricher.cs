using UnityAssetExplorer.Core.Diagnostics;

namespace UnityAssetExplorer.Core.Session;

/// <summary>Named host-selected lightweight metadata post-processing, without hydrating unrelated assets.</summary>
public interface ICatalogEnricher
{
    string Name { get; }
    void Apply(AssetCatalog catalog, DiagnosticBag diagnostics, CancellationToken cancellationToken = default);
}

/// <summary>
/// Optional independent file preparation. The session invokes ReadFile with bounded parallelism,
/// then commits returned metadata in file/object order. Implementations must not mutate the catalog
/// or launch nested parallel work. The original Apply entry point remains available for callers.
/// </summary>
public interface IFileCatalogEnricher : ICatalogEnricher
{
    CatalogFileEnrichment ReadFile(AssetCatalog catalog, AssetFile file,
        CancellationToken cancellationToken = default);
}

/// <summary>A fully validated name association, in declaration order.</summary>
public readonly record struct CatalogAssetName(AssetEntry Entry, string Name);

/// <summary>Private metadata preparation for one file; the session publishes it deterministically.</summary>
public sealed record CatalogFileEnrichment(
    IReadOnlyList<CatalogAssetName> Names,
    IReadOnlyList<Diagnostic> Diagnostics);
