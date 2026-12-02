using System.Text.Json;
using UnityAssetExplorer.Core.Diagnostics;
using UnityAssetExplorer.Core.Export;
using UnityAssetExplorer.Core.IO;
using UnityAssetExplorer.Core.Session;

namespace UnityAssetExplorer.Core.Games.Hoyoverse.Assets;

/// <summary>Current GI payload export: JSON objects/arrays or byte-identical binary, never XOR.</summary>
public sealed class MiHoYoBinDataExporter : IAssetExporter, IAssetExportPathProvider
{
    public int ClassId => 1208;
    public string TypeName => "MiHoYoBinData";

    public IReadOnlyList<ExportPathClaim> GetExportPaths(AssetExportContext context, AssetEntry entry)
        => [new(context.SuggestPath(entry, ".json")), new(context.SuggestPath(entry, ".bin"))];
    public ExportResult Export(AssetExportContext context, AssetEntry entry)
    {
        MiHoYoBinDataView view;
        try { view = MiHoYoBinDataView.Read(entry, context.CancellationToken); }
        catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException or ArgumentException or OverflowException)
        {
            context.Diagnostics.Add(new(DiagnosticSeverity.Error, $"MiHoYoBinData layout is invalid: {ex.Message}", entry.File.DisplayPath, entry.Info.DataOffset, entry.PathId, ex));
            throw;
        }
        if (PayloadJsonWriter.LooksComposite(view.Payload, context.CancellationToken))
        {
            // The payload was already proven to start with an object/array; a rejected write means
            // the body is not valid JSON, so the exact binary below is the only honest output.
            try
            {
                var json = context.Write(entry, ".json",
                    path => PayloadJsonWriter.Write(view.Payload, path, context.CancellationToken));
                return ExportResult.FromWrite(entry, json);
            }
            catch (JsonException) { }
        }
        // A misleading container suffix must not label invalid JSON or binary bytes as JSON.
        var raw = context.Write(entry, ".bin", path =>
        {
            using var output = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16);
            view.Payload.CopyTo(output, context.CancellationToken);
        });
        return ExportResult.FromWrite(entry, raw);
    }
}

