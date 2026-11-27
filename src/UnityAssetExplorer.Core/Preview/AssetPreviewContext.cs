using System.Text.Encodings.Web;
using System.Text.Json;
using UnityAssetExplorer.Core.Assets.Shader;
using UnityAssetExplorer.Core.Diagnostics;
using UnityAssetExplorer.Core.Export;
using UnityAssetExplorer.Core.Formats.TypeTree;
using UnityAssetExplorer.Core.IO.Buffers;
using UnityAssetExplorer.Core.IO.Cache;
using UnityAssetExplorer.Core.Session;

namespace UnityAssetExplorer.Core.Preview;

/// <summary>Per-request state with the actual cancellation token; never shares a canceled decoder context.</summary>
public sealed class AssetPreviewContext : IDisposable
{
    private readonly bool _ownsExports;
    private readonly IProgress<PreviewProgress>? _progress;
    internal AssetPreviewContext(AssetCatalog catalog, TempCache cache, ExportOptions options,
        DiagnosticBag diagnostics, IShaderProgramDisassembler? disassembler, CancellationToken cancellationToken,
        AssetExportContext? sharedExports = null, IProgress<PreviewProgress>? progress = null)
    {
        _progress = progress;
        Catalog = catalog;
        Cache = cache;
        Diagnostics = diagnostics;
        Disassembler = disassembler;
        CancellationToken = cancellationToken;
        _ownsExports = sharedExports is null;
        Exports = sharedExports ?? new(catalog, options, new ExportFileWriter(options.OutputDirectory),
            diagnostics, cache, cancellationToken);
    }
    public AssetCatalog Catalog { get; }
    public TempCache Cache { get; }
    public DiagnosticBag Diagnostics { get; }
    public IShaderProgramDisassembler? Disassembler { get; }
    public CancellationToken CancellationToken { get; }
    public AssetExportContext Exports { get; }
    public IProgress<PreviewProgress>? Progress => _progress;

    /// <summary>Reports a bounded preparation fraction; safe to call from the worker thread.</summary>
    public void ReportProgress(PreviewProgress progress)
    {
        if (progress.Fraction < 0) progress = progress with { Fraction = 0 };
        if (progress.Fraction > 1) progress = progress with { Fraction = 1 };
        _progress?.Report(progress);
    }

    public AssetPreview Text(Action<TextWriter> write, string information)
    {
        using var writer = new PreviewTextWriter(Cache, CancellationToken);
        write(writer);
        return AssetPreview.Text(writer.Complete(), information);
    }
    public AssetPreview Json(Action<Stream> write, string information)
    {
        using var writer = new PreviewTextWriter(Cache, CancellationToken);
        using (var stream = new PreviewUtf8Stream(writer))
        {
            write(stream);
            // Complete the decoder on the success path; Dispose swallows only unwinding errors.
            stream.FlushTail();
        }
        return AssetPreview.Text(writer.Complete(), information);
    }
    public AssetPreview Binary(AssetEntry entry, string information)
    {
        CancellationToken.ThrowIfCancellationRequested();
        return AssetPreview.Text(new PreviewBinaryDocument(entry.Open()), information);
    }

    /// <summary>Cheap metadata for types without a visual preview; never dumps a huge payload.</summary>
    public AssetPreview Metadata(AssetEntry entry, string note)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return Text(writer =>
        {
            writer.WriteLine("Name: " + entry.Name);
            writer.WriteLine("Type: " + entry.TypeName + " (" + entry.ClassId + ")");
            writer.WriteLine("Path ID: " + entry.PathId);
            writer.WriteLine("Size: " + entry.Size + " bytes");
            writer.WriteLine("File: " + entry.File.DisplayPath);
            if (!string.IsNullOrEmpty(entry.File.ContainerPath))
                writer.WriteLine("Container: " + entry.File.ContainerPath);
            writer.WriteLine("Unity: " + entry.File.UnityVersion + "  Target: " + entry.File.TargetPlatform);
            writer.WriteLine("TypeTree: " + (entry.HasTypeTree ? "yes" : "no"));
            writer.WriteLine();
            writer.WriteLine(note);
        }, "Asset metadata");
    }

    public AssetPreview Dump(AssetEntry entry)
    {
        if (!entry.HasTypeTree) return Binary(entry, "Serialized bytes — no TypeTree is present.");
        var layout = entry.File.Index.Types[entry.Info.TypeId].Type!;
        return Json(stream =>
        {
            using var json = new Utf8JsonWriter(stream, new JsonWriterOptions
            {
                Indented = true, MaxDepth = int.MaxValue, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            });
            using var source = entry.Open();
            var order = entry.File.Index.Header.Endianess == 0 ? ByteOrder.LittleEndian : ByteOrder.BigEndian;
            var consumed = TypeTreeJsonReader.Write(layout, source, 0, source.Length, order, json,
                cancellationToken: CancellationToken);
            if (consumed != source.Length) throw new TypeTreeLayoutMismatchException(consumed, source.Length);
        }, "Serialized fields (TypeTree)");
    }
    public void Dispose()
    {
        if (_ownsExports) Exports.Dispose();
    }
}
