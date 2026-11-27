using UnityAssetExplorer.Core.IO;
using UnityAssetExplorer.Core.Session;

namespace UnityAssetExplorer.Core.Export;

/// <summary>
/// Type-independent raw path. It deliberately does not call a typed reader, resolve external
/// payloads, open assemblies, or build a hierarchy. The bytes are the SerializedFile object slice,
/// including its serialized header, not an extracted texture/audio/video payload.
/// </summary>
internal sealed class RawAssetExporter : IAssetExporter, IAssetExportPathProvider
{
    public int ClassId => 0;

    public string TypeName => "Raw";

    public IReadOnlyList<ExportPathClaim> GetExportPaths(AssetExportContext context, AssetEntry entry)
        => [new(context.SuggestPath(entry, ".dat"))];

    public ExportResult Export(AssetExportContext context, AssetEntry entry)
        => Write(context, entry, ".dat");

    internal static ExportResult Write(AssetExportContext context, AssetEntry entry,
        string extension, string? name = null)
    {
        context.CancellationToken.ThrowIfCancellationRequested();
        using var source = entry.Open();
        var result = context.Write(entry, extension, path =>
        {
            using var output = new FileStream(path, FileMode.Create, FileAccess.Write,
                FileShare.None, 1 << 16, FileOptions.SequentialScan);
            source.CopyTo(output, context.CancellationToken);
        }, name);
        return ExportResult.FromWrite(entry, result);
    }
}
