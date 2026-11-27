using UnityAssetExplorer.Core.Session;

namespace UnityAssetExplorer.Core.Export;

/// <summary>
/// Declares possible output names before batch workers decode or publish files. Implementations
/// read naming metadata only, not payloads or pixels. An empty list declares no output; exporters
/// without this capability retain conservative request-ordered publication.
/// </summary>
public interface IAssetExportPathProvider
{
    /// <summary>
    /// All paths the exporter may write, including fallback formats and auxiliary directories.
    /// Paths must stay under the output root. A directory claim includes every file below it.
    /// The actual collision suffix still depends on the exported content's SHA-256.
    /// </summary>
    IReadOnlyList<ExportPathClaim> GetExportPaths(AssetExportContext context, AssetEntry entry);
}
