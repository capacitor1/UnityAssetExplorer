using System.Text.Encodings.Web;
using System.Text.Json;
using UnityAssetExplorer.Core.Formats.TypeTree;
using UnityAssetExplorer.Core.IO.Buffers;
using UnityAssetExplorer.Core.Session;

namespace UnityAssetExplorer.Core.Export;

/// <summary>
/// Type-independent structured dump. When the object carries a TypeTree it streams the same
/// fields the Preview/Dump view produces as JSON; the layout must consume the whole object or the
/// export fails. Only objects without a TypeTree fall back to the complete raw slice, which is
/// intentionally the same bytes as <see cref="ExportMode.Raw"/>.
/// </summary>
internal sealed class DumpAssetExporter : IAssetExporter, IAssetExportPathProvider
{
    public int ClassId => 0;

    public string TypeName => "Dump";

    public IReadOnlyList<ExportPathClaim> GetExportPaths(AssetExportContext context, AssetEntry entry)
        => [new(context.SuggestPath(entry, entry.HasTypeTree ? ".json" : ".dat"))];

    public ExportResult Export(AssetExportContext context, AssetEntry entry)
    {
        context.CancellationToken.ThrowIfCancellationRequested();
        if (!entry.HasTypeTree)
        {
            return RawAssetExporter.Write(context, entry, ".dat");
        }

        var layout = entry.File.Index.Types[entry.Info.TypeId].Type
            ?? throw new InvalidDataException($"Object {entry.PathId} reports a TypeTree but its layout is missing.");
        var order = entry.File.Index.Header.Endianess == 0 ? ByteOrder.LittleEndian : ByteOrder.BigEndian;
        var result = context.Write(entry, ".json", path =>
        {
            using var stream = new FileStream(path, FileMode.Create, FileAccess.Write,
                FileShare.None, 1 << 16, FileOptions.SequentialScan);
            using var json = new Utf8JsonWriter(stream, new JsonWriterOptions
            {
                Indented = true,
                MaxDepth = int.MaxValue,
                Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            });
            using var source = entry.Open();
            var consumed = TypeTreeJsonReader.Write(layout, source, 0, source.Length, order, json,
                cancellationToken: context.CancellationToken);
            json.Flush();
            if (consumed != source.Length)
            {
                throw new TypeTreeLayoutMismatchException(consumed, source.Length);
            }
        });
        return ExportResult.FromWrite(entry, result);
    }
}
