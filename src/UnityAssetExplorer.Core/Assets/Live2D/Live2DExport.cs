using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using UnityAssetExplorer.Core.Assets.Common;
using UnityAssetExplorer.Core.Assets.GameObject;
using UnityAssetExplorer.Core.Assets.MonoBehaviour;
using UnityAssetExplorer.Core.Assets.MonoScript;
using UnityAssetExplorer.Core.Assets.TextAsset;
using UnityAssetExplorer.Core.Assets.Texture2D;
using UnityAssetExplorer.Core.Diagnostics;
using UnityAssetExplorer.Core.Export;
using UnityAssetExplorer.Core.Formats.SerializedFile;
using UnityAssetExplorer.Core.IO;
using UnityAssetExplorer.Core.IO.Buffers;
using UnityAssetExplorer.Core.Session;

namespace UnityAssetExplorer.Core.Assets.Live2D;

public sealed record Live2DExportOptions(string OutputDirectory)
{
    /// <summary>Prefer original model3/motion3/cdi3 TextAssets and only generate missing files.</summary>
    public bool PreferOriginalAssets { get; init; } = true;

    /// <summary>Optional single-model filter for hosts/tests; null exports every discovered model.</summary>
    public string? ModelName { get; init; }

    /// <summary>When set, only these selected MonoBehaviour entries are considered as model roots.</summary>
    public IReadOnlyCollection<AssetEntry>? SelectedEntries { get; init; }

    /// <summary>Scan/export worker count; follows the host's Options parallelism setting.</summary>
    public int MaxDegreeOfParallelism { get; init; } = Environment.ProcessorCount;
}

public sealed record Live2DModelSummary(string Name, string MocPathId, int MocBytes, int Textures, int Motions,
    int Expressions, bool HasPhysics, bool MissingPose);

public sealed record Live2DExportResult(string Model, IReadOnlyList<string> Files, IReadOnlyList<string> Warnings);

public sealed record Live2DExportSummary(IReadOnlyList<Live2DExportResult> Models, IReadOnlyList<string> Warnings)
{
    public int ModelCount => Models.Count;
    public int FileCount => Models.Sum(static model => model.Files.Count);
}

public readonly record struct Live2DProgress(int Completed, int Total, string? Model, string? Message);

/// <summary>
/// Fixed-layout Cubism/Live2D bundle export. It deliberately does not require the Managed folder:
/// the SDK types are recognised from MonoScript objects and their serialized payloads are read by
/// ordered field layouts that must consume each object exactly.
/// </summary>
public static class Live2DExport
{
    private const string TypeDirectoryName = "CubismL2D";

    private static readonly JsonWriterOptions JsonOptions = new()
    {
        Indented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static readonly HashSet<string> ScriptTypes =
    [
        "Live2D.Cubism.Core.CubismMoc",
        "Live2D.Cubism.Core.CubismModel",
        "Live2D.Cubism.Rendering.CubismRenderer",
        "Live2D.Cubism.Rendering.CubismRenderController",
        "Live2D.Cubism.Framework.MotionFade.CubismFadeMotionData",
        "Live2D.Cubism.Framework.MotionFade.CubismFadeMotionList",
        "Live2D.Cubism.Framework.MotionFade.CubismFadeController",
        "Live2D.Cubism.Framework.Expression.CubismExpressionData",
        "Live2D.Cubism.Framework.Expression.CubismExpressionList",
        "Live2D.Cubism.Framework.Expression.CubismExpressionController",
        "Live2D.Cubism.Framework.Physics.CubismPhysicsController",
        "Live2D.Cubism.Framework.Pose.CubismPoseController",
        "Live2D.Cubism.Framework.Pose.CubismPosePart",
        "Live2D.Cubism.Framework.CubismDisplayInfoParameterName",
        "Live2D.Cubism.Framework.CubismDisplayInfoPartName",
        "Live2D.Cubism.Framework.CubismEyeBlinkParameter",
        "Live2D.Cubism.Framework.CubismHitDrawable",
        "CubismDisplayInfoCombinedParameterInfo",
    ];

    public static IReadOnlyList<Live2DModelSummary> Scan(AssetCatalog catalog, DiagnosticBag diagnostics,
        CancellationToken cancellationToken = default)
    {
        var graph = BuildGraph(catalog, diagnostics, null, true, Environment.ProcessorCount, cancellationToken);
        return graph.Models.Select(model => new Live2DModelSummary(
            model.Name, model.MocEntry.PathId.ToString(CultureInfo.InvariantCulture), model.MocBytes.Length,
            model.OriginalModel3?.Textures.Count ?? model.Textures.Count, model.Motions.Count,
            model.Expressions.Count,
            model.PhysicsEntry is not null, model.Pose is null)).ToArray();
    }

    public static Live2DExportSummary Export(AssetCatalog catalog, Live2DExportOptions options,
        DiagnosticBag diagnostics, IProgress<Live2DProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.OutputDirectory);
        var graph = BuildGraph(catalog, diagnostics, options.SelectedEntries, options.PreferOriginalAssets,
            options.MaxDegreeOfParallelism > 0 ? options.MaxDegreeOfParallelism : Environment.ProcessorCount,
            cancellationToken);
        var selected = (options.ModelName is null ? graph.Models :
            graph.Models.Where(model => string.Equals(model.Name, options.ModelName,
                StringComparison.OrdinalIgnoreCase))).ToArray();
        var writer = new ExportFileWriter(options.OutputDirectory);
        var results = new Live2DExportResult?[selected.Length];
        var warnings = new List<string>();
        var reservedDirectories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var directories = new (string Relative, string Leaf)[selected.Length];
        for (var index = 0; index < selected.Length; index++)
        {
            var leaf = ExportPathPolicy.SanitizeSegment(selected[index].Name);
            if (leaf.Length == 0) leaf = "live2d-model";
            var relative = ExportPathPolicy.UniqueDirectory(options.OutputDirectory,
                Path.Combine(TypeDirectoryName, leaf).Replace('\\', '/'), reservedDirectories);
            var slash = relative.LastIndexOf('/');
            directories[index] = (relative, slash < 0 ? relative : relative[(slash + 1)..]);
        }

        var degree = options.MaxDegreeOfParallelism > 0 ? options.MaxDegreeOfParallelism : Environment.ProcessorCount;
        var completed = 0;
        Parallel.For(0, selected.Length, new ParallelOptions
        {
            MaxDegreeOfParallelism = degree,
            CancellationToken = cancellationToken,
        }, index =>
        {
            var model = selected[index];
            var (relativeDirectory, modelDirectory) = directories[index];
            progress?.Report(new(Volatile.Read(ref completed), selected.Length, model.Name, "Exporting Live2D model"));
            var modelWarnings = new List<string>();
            var files = new List<string>();
            try
            {
                if (model.OriginalModel3 is { } original)
                {
                    ExportOriginal(files, model, original, graph.Files, options.OutputDirectory, relativeDirectory,
                        modelDirectory, writer, modelWarnings, cancellationToken);
                }
                else
                {
                    ExportGenerated(files, model, options.OutputDirectory, relativeDirectory,
                        modelDirectory, writer, modelWarnings, cancellationToken);
                }

                results[index] = new(model.Name, files, modelWarnings);
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException or NotSupportedException or
                ArgumentException or OverflowException)
            {
                var message = $"Live2D model '{model.Name}' failed: {ex.Message}";
                diagnostics.Add(new Diagnostic(DiagnosticSeverity.Error, message,
                    model.MocEntry.File.DisplayPath, model.MocEntry.Info.DataOffset, model.MocEntry.PathId, ex));
                results[index] = new(model.Name, files, [message]);
            }

            var done = Interlocked.Increment(ref completed);
            progress?.Report(new(done, selected.Length, model.Name, "Live2D export complete"));
        });

        for (var index = 0; index < results.Length; index++)
        {
            var result = results[index];
            if (result is null) continue;
            var model = selected[index];
            foreach (var warning in result.Warnings)
            {
                var message = model.Name + ": " + warning;
                warnings.Add(message);
                diagnostics.Warning(message, model.MocEntry.File.DisplayPath, model.MocEntry.Info.DataOffset);
            }
        }

        return new(results.OfType<Live2DExportResult>().ToArray(), warnings);
    }

    private static void ExportGenerated(List<string> files, Live2DModel model, string root,
        string relativeDirectory, string modelDirectory, ExportFileWriter writer,
        List<string> warnings, CancellationToken ct)
    {
        var mocName = modelDirectory + ".moc3";
        var mocResult = writer.Write(Path.Combine(root, relativeDirectory, mocName),
            temp => File.WriteAllBytes(temp, model.MocBytes), ct);
        files.Add(mocResult.Path);
        files.Add(WriteText(writer, root, relativeDirectory, modelDirectory + ".model3.json",
            stream => WriteModel3(stream, model, modelDirectory, mocName, warnings), ct));
        if (model.Physics is not null)
        {
            files.Add(WriteText(writer, root, relativeDirectory, modelDirectory + ".physics3.json",
                stream => WritePhysics(stream, model.Physics), ct));
        }

        if (model.Pose is not null)
        {
            files.Add(WriteText(writer, root, relativeDirectory, modelDirectory + ".pose3.json",
                stream => WritePose(stream, model.Pose), ct));
        }

        for (var i = 0; i < model.Expressions.Count; i++)
        {
            var expression = model.Expressions[i];
            var name = "expressions/" + ExpressionBaseName(expression.Name, i) + ".exp3.json";
            files.Add(WriteText(writer, root, relativeDirectory, name,
                stream => WriteExpression(stream, expression), ct));
        }

        for (var i = 0; i < model.Motions.Count; i++)
        {
            var motion = model.Motions[i];
            var name = "motions/" + MotionBaseName(motion.MotionName, i) + ".motion3.json";
            files.Add(WriteText(writer, root, relativeDirectory, name,
                stream => WriteMotion(stream, motion), ct));
        }

        if (model.Parameters.Count > 0 || model.Parts.Count > 0)
        {
            files.Add(WriteText(writer, root, relativeDirectory, modelDirectory + ".cdi3.json",
                stream => WriteCdi3(stream, model), ct));
        }

        for (var i = 0; i < model.Textures.Count; i++)
        {
            var texture = model.Textures[i];
            var name = "textures/" + Safe(texture.Name, "texture" + i.ToString(CultureInfo.InvariantCulture)) + ".png";
            var textureView = Texture2DView.Read(texture.Entry);
            var result = writer.Write(Path.Combine(root, relativeDirectory, name),
                temp => textureView.ExportPng(temp), ct);
            files.Add(result.Path);
        }

        if (model.Textures.Count == 0)
            warnings.Add("No reliable serialized texture reference was found; model3 Textures will be empty.");
    }

    private static void ExportOriginal(List<string> files, Live2DModel model, Live2DOriginalModel original,
        Live2DFileIndex fileIndex, string root, string relativeDirectory, string modelDirectory,
        ExportFileWriter writer, List<string> warnings,
        CancellationToken ct)
    {
        var model3Name = modelDirectory + ".model3.json";
        var model3Result = writer.Write(Path.Combine(root, relativeDirectory, model3Name),
            temp => WriteEntry(temp, original.Model3Entry, ct), ct);
        files.Add(model3Result.Path);

        var mocName = SanitizeReferencePath(original.MocPath, modelDirectory + ".moc3");
        var mocResult = writer.Write(Path.Combine(root, relativeDirectory, mocName),
            temp => File.WriteAllBytes(temp, model.MocBytes), ct);
        files.Add(mocResult.Path);

        if (original.Textures.Count > 0)
        {
            for (var i = 0; i < original.Textures.Count; i++)
            {
                var reference = original.Textures[i];
                var texture = fileIndex.FindTexture(reference, original.Model3Entry.File, out var ambiguous);
                if (texture is null)
                {
                    warnings.Add(ambiguous
                        ? $"Texture '{reference}' has multiple same-named candidates without a reliable owner; skipped."
                        : $"Texture '{reference}' referenced by the original model3 was not found.");
                    continue;
                }

                var path = SanitizeReferencePath(reference,
                    "textures/" + Safe(Path.GetFileNameWithoutExtension(reference),
                        "texture" + i.ToString(CultureInfo.InvariantCulture)) + ".png");
                var textureView = Texture2DView.Read(texture);
                var result = writer.Write(Path.Combine(root, relativeDirectory, path),
                    temp => textureView.ExportPng(temp), ct);
                files.Add(result.Path);
            }
        }
        else if (model.Textures.Count > 0)
        {
            warnings.Add("The original model3 has no Textures entries; serialized renderer textures were not referenced.");
        }
        else
        {
            warnings.Add("The original model3 has no Textures entries and no serialized texture reference was found.");
        }

        foreach (var reference in original.TextReferences)
        {
            var path = SanitizeReferencePath(reference.Path,
                reference.Kind + "_" + reference.Index.ToString(CultureInfo.InvariantCulture));
            if (reference.Entry is not null)
            {
                var result = writer.Write(Path.Combine(root, relativeDirectory, path),
                    temp => WriteEntry(temp, reference.Entry, ct), ct);
                files.Add(result.Path);
                continue;
            }

            switch (reference.Kind)
            {
                case Live2DReferenceKind.Motion when reference.Index < model.Motions.Count:
                    files.Add(WriteText(writer, root, relativeDirectory, path,
                        stream => WriteMotion(stream, model.Motions[reference.Index]), ct));
                    break;
                case Live2DReferenceKind.Expression when reference.Index < model.Expressions.Count:
                    files.Add(WriteText(writer, root, relativeDirectory, path,
                        stream => WriteExpression(stream, model.Expressions[reference.Index]), ct));
                    break;
                case Live2DReferenceKind.DisplayInfo when model.Parameters.Count > 0 || model.Parts.Count > 0:
                    files.Add(WriteText(writer, root, relativeDirectory, path,
                        stream => WriteCdi3(stream, model), ct));
                    break;
                case Live2DReferenceKind.Physics when model.Physics is not null:
                    files.Add(WriteText(writer, root, relativeDirectory, path,
                        stream => WritePhysics(stream, model.Physics), ct));
                    break;
                case Live2DReferenceKind.Pose when model.Pose is not null:
                    files.Add(WriteText(writer, root, relativeDirectory, path,
                        stream => WritePose(stream, model.Pose), ct));
                    break;
                default:
                    warnings.Add($"Original reference '{reference.Path}' has no source data.");
                    break;
            }
        }
    }

    private static void WriteEntry(string path, AssetEntry entry, CancellationToken ct)
    {
        var view = TextAssetView.Read(entry, ct);
        using var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16);
        view.CopyTo(stream);
    }

    private static string SanitizeReferencePath(string reference, string fallback)
    {
        var normalized = reference.Replace('\\', '/');
        var directory = ExportPathPolicy.SanitizeDirectory(Path.GetDirectoryName(normalized));
        var leaf = ExportPathPolicy.SanitizeSegment(Path.GetFileName(normalized));
        if (leaf.Length == 0)
            leaf = ExportPathPolicy.SanitizeSegment(fallback);
        if (leaf.Length == 0) leaf = "file";
        return directory.Length == 0 ? leaf : Path.Combine(directory, leaf);
    }

    private static string WriteText(ExportFileWriter writer, string root, string directory, string relative,
        Action<Stream> write, CancellationToken cancellationToken)
    {
        return writer.Write(Path.Combine(root, directory, relative), temp =>
        {
            using var buffer = new MemoryStream();
            write(buffer);
            // With UnsafeRelaxedJsonEscaping the payload is already UTF-8 without \u escapes for
            // ordinary text, so the common case copies bytes directly instead of materializing a
            // string (and possibly a second StringBuilder copy).
            var containsEscape = ContainsUnicodeEscape(buffer.GetBuffer().AsSpan(0, (int)buffer.Length));
            using var output = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None,
                1 << 16, FileOptions.SequentialScan);
            if (!containsEscape)
            {
                buffer.Position = 0;
                buffer.CopyTo(output);
                return;
            }

            buffer.Position = 0;
            using var reader = new StreamReader(buffer, Encoding.UTF8, detectEncodingFromByteOrderMarks: false,
                bufferSize: 4096, leaveOpen: true);
            var json = reader.ReadToEnd();
            output.Write(Encoding.UTF8.GetBytes(DecodeUnicodeEscapes(json)));
        }, cancellationToken).Path;
    }

    private static bool ContainsUnicodeEscape(ReadOnlySpan<byte> utf8)
    {
        for (var i = 0; i + 1 < utf8.Length; i++)
            if (utf8[i] == (byte)'\\' && utf8[i + 1] == (byte)'u') return true;
        return false;
    }

    /// <summary>
    /// Cubism's JSON reader displays <c>\uXXXX</c> literally, so non-ASCII names are written as
    /// UTF-8 text. Escapes required by JSON (control characters and escaped backslashes) are kept.
    /// </summary>
    private static string DecodeUnicodeEscapes(string text)
    {
        if (!text.Contains("\\u", StringComparison.Ordinal)) return text;
        var result = new StringBuilder(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '\\' && i + 1 < text.Length)
            {
                if (text[i + 1] == '\\')
                {
                    result.Append('\\').Append('\\');
                    i++;
                    continue;
                }
                if (text[i + 1] == 'u' && i + 5 < text.Length &&
                    TryParseHex(text.AsSpan(i + 2, 4), out var code))
                {
                    if (code < 0x20 || code == '"' || code == '\\')
                    {
                        result.Append(text, i, 6);
                    }
                    else
                    {
                        result.Append((char)code);
                    }
                    i += 5;
                    continue;
                }
            }
            result.Append(text[i]);
        }
        return result.ToString();
    }

    private static bool TryParseHex(ReadOnlySpan<char> text, out int value)
    {
        value = 0;
        foreach (var ch in text)
        {
            var digit = ch switch
            {
                >= '0' and <= '9' => ch - '0',
                >= 'a' and <= 'f' => ch - 'a' + 10,
                >= 'A' and <= 'F' => ch - 'A' + 10,
                _ => -1,
            };
            if (digit < 0) return false;
            value = (value << 4) | digit;
        }
        return true;
    }

    private static string MotionBaseName(string path, int index)
    {
        var name = Path.GetFileName(path);
        const string suffix = ".motion3.json";
        if (name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) name = name[..^suffix.Length];
        return Safe(name, "motion" + index.ToString(CultureInfo.InvariantCulture));
    }

    private static string ExpressionBaseName(string name, int index)
    {
        var leaf = Path.GetFileName(name);
        if (leaf.EndsWith(".exp3.json", StringComparison.OrdinalIgnoreCase)) leaf = leaf[..^10];
        else if (leaf.EndsWith(".exp3", StringComparison.OrdinalIgnoreCase)) leaf = leaf[..^5];
        return Safe(leaf, "exp" + index.ToString(CultureInfo.InvariantCulture));
    }

    private static string Safe(string value, string fallback)
    {
        var safe = ExportPathPolicy.SanitizeSegment(value);
        return safe.Length == 0 ? fallback : safe;
    }

    private static void WriteModel3(Stream stream, Live2DModel model, string directory, string mocName, List<string> warnings)
    {
        using var json = new Utf8JsonWriter(stream, JsonOptions);
        json.WriteStartObject();
        json.WriteNumber("Version", 3);
        json.WriteStartObject("FileReferences");
        json.WriteString("Moc", mocName);
        if (model.Physics is not null) json.WriteString("Physics", directory + ".physics3.json");
        if (model.Pose is not null) json.WriteString("Pose", directory + ".pose3.json");
        if (model.Parameters.Count > 0 || model.Parts.Count > 0)
            json.WriteString("DisplayInfo", directory + ".cdi3.json");
        json.WriteStartArray("Textures");
        for (var i = 0; i < model.Textures.Count; i++)
            json.WriteStringValue("textures/" + Safe(model.Textures[i].Name, "texture" + i.ToString(CultureInfo.InvariantCulture)) + ".png");
        json.WriteEndArray();
        if (model.Motions.Count > 0)
        {
            json.WriteStartObject("Motions");
            json.WriteStartArray("Idle");
            for (var i = 0; i < model.Motions.Count; i++)
            {
                json.WriteStartObject();
                json.WriteString("File", "motions/" + MotionBaseName(model.Motions[i].MotionName, i) + ".motion3.json");
                json.WriteEndObject();
            }
            json.WriteEndArray();
            json.WriteEndObject();
        }
        if (model.Expressions.Count > 0)
        {
            json.WriteStartArray("Expressions");
            for (var i = 0; i < model.Expressions.Count; i++)
            {
                json.WriteStartObject();
                json.WriteString("Name", ExpressionBaseName(model.Expressions[i].Name, i));
                json.WriteString("File", "expressions/" + ExpressionBaseName(model.Expressions[i].Name, i) + ".exp3.json");
                json.WriteEndObject();
            }
            json.WriteEndArray();
        }
        json.WriteEndObject();
        json.WriteStartArray("Groups");
        WriteGroup(json, "EyeBlink", model.EyeBlink);
        WriteGroup(json, "LipSync", Array.Empty<string>());
        json.WriteEndArray();
        json.WriteStartArray("HitAreas");
        foreach (var hit in model.HitAreas)
        {
            json.WriteStartObject();
            json.WriteString("Id", hit);
            json.WriteString("Name", hit);
            json.WriteEndObject();
        }
        json.WriteEndArray();
        json.WriteEndObject();
        if (model.Pose is null && model.PoseEntry is not null)
            warnings.Add("Pose3 data is not recoverable: the bundle has no CubismPosePart tags; omitted.");
        if (model.PhysicsError is not null)
            warnings.Add("Physics3 data was not exported: " + model.PhysicsError);
    }

    private static void WriteGroup(Utf8JsonWriter json, string name, IReadOnlyList<string> ids)
    {
        if (ids.Count == 0) return;
        json.WriteStartObject();
        json.WriteString("Target", "Parameter");
        json.WriteString("Name", name);
        json.WriteStartArray("Ids");
        foreach (var id in ids) json.WriteStringValue(id);
        json.WriteEndArray();
        json.WriteEndObject();
    }

    private static void WriteExpression(Stream stream, Live2DExpression expression)
    {
        using var json = new Utf8JsonWriter(stream, JsonOptions);
        json.WriteStartObject();
        json.WriteString("Type", expression.Type);
        json.WriteNumber("FadeInTime", expression.FadeIn);
        json.WriteNumber("FadeOutTime", expression.FadeOut);
        json.WriteStartArray("Parameters");
        foreach (var parameter in expression.Parameters)
        {
            json.WriteStartObject();
            json.WriteString("Id", parameter.Id);
            json.WriteNumber("Value", parameter.Value);
            json.WriteString("Blend", parameter.Blend switch
            {
                1 => "Multiply",
                2 => "Overwrite",
                _ => "Add",
            });
            json.WriteEndObject();
        }
        json.WriteEndArray();
        json.WriteEndObject();
    }

    private static void WriteMotion(Stream stream, Live2DMotion motion)
    {
        if (motion.ParameterIds.Count != motion.Curves.Count)
            throw new InvalidDataException(
                $"Live2D motion '{motion.MotionName}' has {motion.ParameterIds.Count} parameter ids " +
                $"but {motion.Curves.Count} curves.");
        var curves = new List<(string Id, Live2DKeyframe[] Keys)>(motion.ParameterIds.Count);
        for (var i = 0; i < motion.ParameterIds.Count; i++)
        {
            var keys = motion.Curves[i];
            if (string.IsNullOrEmpty(motion.ParameterIds[i]) || keys.Length == 0) continue;
            for (var k = 1; k < keys.Length; k++)
            {
                if (!(keys[k].Time > keys[k - 1].Time))
                    throw new InvalidDataException(
                        $"Live2D motion '{motion.MotionName}' curve '{motion.ParameterIds[i]}' has non-increasing key times.");
            }
            curves.Add((motion.ParameterIds[i], keys));
        }
        var segmentCount = curves.Sum(static curve => curve.Keys.Length - 1);
        var pointCount = curves.Sum(static curve => curve.Keys.Length);
        using var json = new Utf8JsonWriter(stream, JsonOptions);
        json.WriteStartObject();
        json.WriteNumber("Version", 3);
        json.WriteStartObject("Meta");
        json.WriteNumber("Duration", motion.MotionLength);
        json.WriteNumber("Fps", 30);
        json.WriteBoolean("Loop", true);
        json.WriteBoolean("AreBeziersRestricted", true);
        json.WriteNumber("CurveCount", curves.Count);
        json.WriteNumber("TotalSegmentCount", segmentCount);
        json.WriteNumber("TotalPointCount", pointCount);
        json.WriteNumber("UserDataCount", 0);
        json.WriteNumber("TotalUserDataSize", 0);
        json.WriteNumber("FadeInTime", motion.FadeIn);
        json.WriteNumber("FadeOutTime", motion.FadeOut);
        json.WriteEndObject();
        json.WriteStartArray("Curves");
        foreach (var (id, keys) in curves)
        {
            json.WriteStartObject();
            json.WriteString("Target", "Parameter");
            json.WriteString("Id", id);
            json.WriteNumber("FadeInTime", motion.FadeIn);
            json.WriteNumber("FadeOutTime", motion.FadeOut);
            json.WriteStartArray("Segments");
            json.WriteNumberValue(keys[0].Time);
            json.WriteNumberValue(keys[0].Value);
            for (var k = 1; k < keys.Length; k++)
            {
                var previous = keys[k - 1];
                var current = keys[k];
                var duration = current.Time - previous.Time;
                if (float.IsFinite(previous.OutSlope) && float.IsFinite(current.InSlope))
                {
                    json.WriteNumberValue(2); // cubic bezier
                    json.WriteNumberValue(1d / 3d);
                    json.WriteNumberValue(previous.Value + previous.OutSlope * duration / 3d);
                    json.WriteNumberValue(2d / 3d);
                    json.WriteNumberValue(current.Value - current.InSlope * duration / 3d);
                }
                else
                {
                    json.WriteNumberValue(0); // linear fallback for infinite/non-finite tangents
                }
                json.WriteNumberValue(current.Time);
                json.WriteNumberValue(current.Value);
            }
            json.WriteEndArray();
            json.WriteEndObject();
        }
        json.WriteEndArray();
        json.WriteEndObject();
    }


    private static void WritePose(Stream stream, IReadOnlyList<IReadOnlyList<Live2DPosePart>> pose)
    {
        using var json = new Utf8JsonWriter(stream, JsonOptions);
        json.WriteStartObject();
        json.WriteString("Type", "Live2D Pose");
        json.WriteNumber("FadeInTime", 0.5);
        json.WriteNumber("FadeOutTime", 0.5);
        json.WriteStartArray("Groups");
        foreach (var group in pose)
        {
            json.WriteStartArray();
            foreach (var part in group)
            {
                json.WriteStartObject();
                json.WriteString("Id", part.Id);
                json.WriteStartArray("Link");
                foreach (var link in part.Link) json.WriteStringValue(link);
                json.WriteEndArray();
                json.WriteEndObject();
            }
            json.WriteEndArray();
        }
        json.WriteEndArray();
        json.WriteEndObject();
    }

    private static void WritePhysics(Stream stream, Live2DPhysics physics)
    {
        using var json = new Utf8JsonWriter(stream, JsonOptions);
        json.WriteStartObject();
        json.WriteNumber("Version", 3);
        json.WriteStartObject("Meta");
        json.WriteNumber("PhysicsSettingCount", physics.SubRigs.Count);
        json.WriteNumber("TotalInputCount", physics.SubRigs.Sum(static rig => rig.Inputs.Count));
        json.WriteNumber("TotalOutputCount", physics.SubRigs.Sum(static rig => rig.Outputs.Count));
        json.WriteNumber("VertexCount", physics.SubRigs.Sum(static rig => rig.Particles.Count));
        json.WriteNumber("Fps", physics.Fps);
        json.WriteStartObject("EffectiveForces");
        json.WriteStartObject("Gravity"); json.WriteNumber("X", physics.GravityX); json.WriteNumber("Y", physics.GravityY); json.WriteEndObject();
        json.WriteStartObject("Wind"); json.WriteNumber("X", physics.WindX); json.WriteNumber("Y", physics.WindY); json.WriteEndObject();
        json.WriteEndObject();
        json.WriteStartArray("PhysicsDictionary");
        for (var i = 0; i < physics.SubRigs.Count; i++)
        {
            json.WriteStartObject();
            json.WriteString("Id", PhysicsSettingId(i));
            json.WriteString("Name", string.IsNullOrWhiteSpace(physics.SubRigs[i].Name)
                ? PhysicsSettingId(i) : physics.SubRigs[i].Name);
            json.WriteEndObject();
        }
        json.WriteEndArray();
        json.WriteEndObject();
        json.WriteStartArray("PhysicsSettings");
        for (var i = 0; i < physics.SubRigs.Count; i++)
        {
            var rig = physics.SubRigs[i];
            json.WriteStartObject();
            json.WriteString("Id", PhysicsSettingId(i));
            json.WriteStartArray("Input");
            foreach (var input in rig.Inputs)
            {
                json.WriteStartObject();
                json.WriteStartObject("Source"); json.WriteString("Target", "Parameter"); json.WriteString("Id", input.SourceId); json.WriteEndObject();
                json.WriteNumber("Weight", input.Weight);
                json.WriteString("Type", PhysicsType(input.TranslationX, input.TranslationY, input.AngleScale));
                json.WriteBoolean("Reflect", input.Inverted);
                json.WriteEndObject();
            }
            json.WriteEndArray();
            json.WriteStartArray("Output");
            foreach (var output in rig.Outputs)
            {
                json.WriteStartObject();
                json.WriteStartObject("Destination"); json.WriteString("Target", "Parameter"); json.WriteString("Id", output.DestinationId); json.WriteEndObject();
                json.WriteNumber("VertexIndex", output.ParticleIndex);
                json.WriteNumber("Scale", PhysicsScale(output.TranslationX, output.TranslationY, output.AngleScale));
                json.WriteNumber("Weight", output.Weight);
                json.WriteString("Type", PhysicsType(output.TranslationX, output.TranslationY, output.AngleScale));
                json.WriteBoolean("Reflect", output.Inverted);
                json.WriteEndObject();
            }
            json.WriteEndArray();
            json.WriteStartArray("Vertices");
            foreach (var particle in rig.Particles)
            {
                json.WriteStartObject();
                json.WriteStartObject("Position"); json.WriteNumber("X", particle.X); json.WriteNumber("Y", particle.Y); json.WriteEndObject();
                json.WriteNumber("Mobility", particle.Mobility);
                json.WriteNumber("Delay", particle.Delay);
                json.WriteNumber("Acceleration", particle.Acceleration);
                json.WriteNumber("Radius", particle.Radius);
                json.WriteEndObject();
            }
            json.WriteEndArray();
            json.WriteStartObject("Normalization");
            WriteNormalization(json, "Position", rig.Position);
            WriteNormalization(json, "Angle", rig.Angle);
            json.WriteEndObject();
            json.WriteEndObject();
        }
        json.WriteEndArray();
        json.WriteEndObject();
    }

    private static void WriteNormalization(Utf8JsonWriter json, string name, Live2DNormalization normalization)
    {
        json.WriteStartObject(name);
        json.WriteNumber("Minimum", normalization.Minimum);
        json.WriteNumber("Default", normalization.Default);
        json.WriteNumber("Maximum", normalization.Maximum);
        json.WriteEndObject();
    }

    private static string PhysicsType(float x, float y, float angle)
        => Math.Abs(angle) > 0.0001f ? "Angle" : Math.Abs(y) > Math.Abs(x) ? "Y" : "X";

    private static string PhysicsSettingId(int index)
        => "PhysicsSetting" + (index + 1).ToString(CultureInfo.InvariantCulture);

    private static float PhysicsScale(float x, float y, float angle)
        => Math.Abs(angle) > 0.0001f ? Math.Abs(angle) : Math.Max(Math.Abs(x), Math.Abs(y));

    private static Live2DPhysics ReadPhysics(AssetEntry entry, CancellationToken ct)
    {
        var view = MonoBehaviourView.Read(entry, ct);
        using var source = entry.Open();
        var cursor = CreateCursor(source, view, entry);
        var subRigCount = cursor.ReadCount(1);
        var rigs = new List<Live2DSubRig>(subRigCount);
        for (var i = 0; i < subRigCount; i++)
        {
            var name = cursor.ReadAlignedString();
            var inputCount = cursor.ReadCount(1);
            var inputs = new List<Live2DPhysicsInput>(inputCount);
            for (var k = 0; k < inputCount; k++)
            {
                var sourceId = cursor.ReadAlignedString();
                var x = cursor.ReadSingle(); var y = cursor.ReadSingle();
                var angle = cursor.ReadSingle(); var weight = cursor.ReadSingle();
                var component = cursor.ReadInt32(); var inverted = cursor.ReadBoolean(); cursor.Align(4);
                inputs.Add(new(sourceId, x, y, angle, weight, component, inverted));
            }
            var outputCount = cursor.ReadCount(1);
            var outputs = new List<Live2DPhysicsOutput>(outputCount);
            for (var k = 0; k < outputCount; k++)
            {
                var destinationId = cursor.ReadAlignedString();
                var particleIndex = cursor.ReadInt32();
                var x = cursor.ReadSingle(); var y = cursor.ReadSingle();
                var angle = cursor.ReadSingle(); var weight = cursor.ReadSingle();
                var component = cursor.ReadInt32(); var inverted = cursor.ReadBoolean(); cursor.Align(4);
                outputs.Add(new(destinationId, particleIndex, x, y, angle, weight, component, inverted));
            }
            var particleCount = cursor.ReadCount(24);
            var particles = new List<Live2DParticle>(particleCount);
            for (var k = 0; k < particleCount; k++)
                particles.Add(new(cursor.ReadSingle(), cursor.ReadSingle(), cursor.ReadSingle(),
                    cursor.ReadSingle(), cursor.ReadSingle(), cursor.ReadSingle()));
            var position = ReadNormalization(cursor);
            var angleNormalization = ReadNormalization(cursor);
            rigs.Add(new(name, inputs, outputs, particles, position, angleNormalization));
        }
        var gravityX = cursor.ReadSingle(); var gravityY = cursor.ReadSingle();
        var windX = cursor.ReadSingle(); var windY = cursor.ReadSingle();
        var fps = cursor.ReadSingle();
        EnsureConsumed(cursor, entry, "CubismPhysicsController");
        return new(gravityX, gravityY, windX, windY, fps, rigs);
    }

    private static Live2DNormalization ReadNormalization(SourceCursor cursor)
    {
        var maximum = cursor.ReadSingle();
        var minimum = cursor.ReadSingle();
        var defaultValue = cursor.ReadSingle();
        return new(minimum, defaultValue, maximum);
    }

    private static void WriteCdi3(Stream stream, Live2DModel model)
    {
        using var json = new Utf8JsonWriter(stream, JsonOptions);
        json.WriteStartObject();
        json.WriteNumber("Version", 3);
        json.WriteStartArray("Parameters");
        foreach (var value in model.Parameters)
        {
            json.WriteStartObject(); json.WriteString("Id", value.Id); json.WriteString("Name", value.Name); json.WriteEndObject();
        }
        json.WriteEndArray();
        json.WriteStartArray("Parts");
        foreach (var value in model.Parts)
        {
            json.WriteStartObject(); json.WriteString("Id", value.Id); json.WriteString("Name", value.Name); json.WriteEndObject();
        }
        json.WriteEndArray();
        json.WriteEndObject();
    }

    private static Live2DGraph BuildGraph(AssetCatalog catalog, DiagnosticBag diagnostics,
        IReadOnlyCollection<AssetEntry>? selectedEntries, bool preferOriginalAssets, int maxDegree,
        CancellationToken ct)
    {
        var scripts = new ConcurrentDictionary<(AssetFile, long), Lazy<MonoScriptInfo?>>();
        var candidates = catalog.OfClass((int)ClassId.MonoBehaviour).ToArray();
        var scanned = new Live2DObject?[candidates.Length];
        Parallel.For(0, candidates.Length, new ParallelOptions
        {
            MaxDegreeOfParallelism = maxDegree,
            CancellationToken = ct,
        }, index =>
        {
            var entry = candidates[index];
            MonoBehaviourView view;
            try { view = MonoBehaviourView.Read(entry, ct); }
            catch (Exception ex) when (ex is InvalidDataException or IOException or ArgumentException)
            {
                diagnostics.Warning($"Live2D scan skipped MonoBehaviour: {ex.Message}", entry.File.DisplayPath,
                    entry.Info.DataOffset, ex);
                return;
            }

            var scriptEntry = catalog.Resolve(view.Script, entry.File);
            MonoScriptInfo? script = null;
            if (scriptEntry is not null)
            {
                var key = (scriptEntry.File, scriptEntry.PathId);
                script = scripts.GetOrAdd(key, _ => new Lazy<MonoScriptInfo?>(() =>
                {
                    try { return MonoScriptView.Read(scriptEntry); }
                    catch (Exception ex) when (ex is InvalidDataException or IOException or ArgumentException)
                    {
                        return null;
                    }
                })).Value;
            }

            if (script is null || !ScriptTypes.Contains(script.FullName)) return;
            var objectKey = catalog.Resolve(view.GameObject, entry.File);
            scanned[index] = new(entry, view, script.FullName, objectKey);
        });

        var entries = new List<Live2DObject>(scanned.Length);
        foreach (var value in scanned) if (value is not null) entries.Add(value);

        var fileIndex = Live2DFileIndex.Build(catalog, ct);
        if (selectedEntries is not null)
            return BuildSelectedGraph(catalog, selectedEntries, fileIndex, diagnostics, preferOriginalAssets, ct);
        var hierarchy = SceneHierarchy.BuildPlan(catalog, diagnostics, ct);
        var byNode = new Dictionary<HierarchyNode, List<Live2DObject>>(ReferenceEqualityComparer.Instance);
        foreach (var value in entries)
        {
            if (value.GameObjectKey is null) continue;
            var node = hierarchy.GetNode(value.GameObjectKey);
            if (node is null) continue;
            if (!byNode.TryGetValue(node, out var list)) byNode.Add(node, list = []);
            list.Add(value);
        }
        var modelObjects = entries.Where(static value => value.Type == "Live2D.Cubism.Core.CubismModel").ToArray();
        var built = new Live2DModel?[modelObjects.Length];
        Parallel.For(0, modelObjects.Length, new ParallelOptions
        {
            MaxDegreeOfParallelism = maxDegree,
            CancellationToken = ct,
        }, index =>
        {
            var modelObject = modelObjects[index];
            var groupKey = modelObject.GameObjectKey;
            if (groupKey is null) return;
            var group = Descendants(hierarchy, groupKey, byNode);
            if (group.Count == 0 || !group.Any(static value =>
                value.Type.Contains("CubismDisplayInfoParameterName", StringComparison.Ordinal)))
            {
                group = entries.Where(value => value.GameObjectKey is not null &&
                    IsDescendant(catalog, value.GameObjectKey, groupKey, ct)).ToList();
            }
            if (group.Count == 0) return;
            try
            {
                built[index] = ReadModel(catalog, group, fileIndex, diagnostics, preferOriginalAssets, ct);
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException or NotSupportedException or
                ArgumentException or OverflowException)
            {
                diagnostics.Add(new Diagnostic(DiagnosticSeverity.Warning,
                    $"Live2D model skipped: {ex.Message}", modelObject.Entry.File.DisplayPath,
                    modelObject.Entry.Info.DataOffset, modelObject.Entry.PathId, ex));
            }
        });

        var models = new List<Live2DModel>(built.Length);
        foreach (var model in built) if (model is not null) models.Add(model);
        return new(models, fileIndex);
    }

    private static Live2DGraph BuildSelectedGraph(AssetCatalog catalog,
        IReadOnlyCollection<AssetEntry> selectedEntries, Live2DFileIndex files, DiagnosticBag diagnostics,
        bool preferOriginalAssets, CancellationToken ct)
    {
        var models = new List<Live2DModel>();
        var seenModels = new HashSet<(AssetFile, long)>();
        var scripts = new Dictionary<(AssetFile, long), MonoScriptInfo?>();
        foreach (var entry in selectedEntries)
        {
            ct.ThrowIfCancellationRequested();
            if (entry.ClassId != (int)ClassId.MonoBehaviour) continue;
            var root = FindModelRoot(catalog, entry, scripts, ct);
            if (root is null || !seenModels.Add((root.File, root.PathId))) continue;
            try
            {
                var group = CollectModelGroup(catalog, root, scripts, ct);
                var model = ReadModel(catalog, group, files, diagnostics, preferOriginalAssets, ct);
                if (model is not null) models.Add(model);
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException or NotSupportedException or
                ArgumentException or OverflowException)
            {
                diagnostics.Add(new Diagnostic(DiagnosticSeverity.Warning,
                    $"Live2D selected model skipped: {ex.Message}", root.File.DisplayPath,
                    root.Info.DataOffset, root.PathId, ex));
            }
        }

        return new(models, files);
    }

    private static AssetEntry? FindModelRoot(AssetCatalog catalog, AssetEntry selected,
        Dictionary<(AssetFile, long), MonoScriptInfo?> scripts, CancellationToken ct)
    {
        MonoBehaviourView view;
        try { view = MonoBehaviourView.Read(selected, ct); }
        catch (Exception ex) when (ex is InvalidDataException or IOException or ArgumentException)
        {
            return null;
        }

        var script = ResolveMbScript(catalog, selected, view, scripts, ct);
        if (script?.FullName == "Live2D.Cubism.Core.CubismModel") return selected;
        var gameObject = catalog.Resolve(view.GameObject, selected.File);
        var visited = new HashSet<(AssetFile, long)>();
        while (gameObject is not null && visited.Add((gameObject.File, gameObject.PathId)))
        {
            ct.ThrowIfCancellationRequested();
            var model = FindComponent(catalog, gameObject, "Live2D.Cubism.Core.CubismModel", scripts, ct);
            if (model is not null) return model;
            var transform = FindTransform(catalog, gameObject, ct);
            if (transform is null) break;
            var transformView = TransformView.Read(transform, ct);
            if (transformView.Father.IsNull) break;
            var parentTransform = catalog.Resolve(transformView.Father, transform.File);
            if (parentTransform is null) break;
            var parentView = TransformView.Read(parentTransform, ct);
            gameObject = catalog.Resolve(parentView.GameObject, parentTransform.File);
        }

        return null;
    }

    private static List<Live2DObject> CollectModelGroup(AssetCatalog catalog, AssetEntry root,
        Dictionary<(AssetFile, long), MonoScriptInfo?> scripts, CancellationToken ct)
    {
        var result = new List<Live2DObject>();
        var stack = new Stack<AssetEntry>();
        var visited = new HashSet<(AssetFile, long)>();
        stack.Push(root);
        while (stack.TryPop(out var gameObject))
        {
            ct.ThrowIfCancellationRequested();
            if (!visited.Add((gameObject.File, gameObject.PathId))) continue;
            GameObjectView gameObjectView;
            try { gameObjectView = GameObjectView.Read(gameObject, ct); }
            catch (Exception ex) when (ex is InvalidDataException or IOException or ArgumentException) { continue; }

            AssetEntry? transform = null;
            foreach (var pointer in gameObjectView.Components)
            {
                var component = catalog.Resolve(pointer, gameObject.File);
                if (component is null) continue;
                if (transform is null &&
                    (component.ClassId == (int)ClassId.Transform ||
                     component.ClassId == (int)ClassId.RectTransform))
                {
                    transform = component;
                }
                if (component.ClassId != (int)ClassId.MonoBehaviour) continue;
                MonoBehaviourView view;
                try { view = MonoBehaviourView.Read(component, ct); }
                catch (Exception ex) when (ex is InvalidDataException or IOException or ArgumentException) { continue; }
                var script = ResolveMbScript(catalog, component, view, scripts, ct);
                if (script is not null && ScriptTypes.Contains(script.FullName))
                    result.Add(new(component, view, script.FullName, gameObject));
            }

            if (transform is null) continue;
            TransformView transformView;
            try { transformView = TransformView.Read(transform, ct); }
            catch (Exception ex) when (ex is InvalidDataException or IOException or ArgumentException) { continue; }
            foreach (var childPointer in transformView.Children)
            {
                var childTransform = catalog.Resolve(childPointer, transform.File);
                if (childTransform is null) continue;
                TransformView childView;
                try { childView = TransformView.Read(childTransform, ct); }
                catch (Exception ex) when (ex is InvalidDataException or IOException or ArgumentException) { continue; }
                var childGameObject = catalog.Resolve(childView.GameObject, childTransform.File);
                if (childGameObject is not null) stack.Push(childGameObject);
            }
        }

        return result;
    }

    private static AssetEntry? FindComponent(AssetCatalog catalog, AssetEntry gameObject, string type,
        Dictionary<(AssetFile, long), MonoScriptInfo?> scripts, CancellationToken ct)
    {
        GameObjectView view;
        try { view = GameObjectView.Read(gameObject, ct); }
        catch (Exception ex) when (ex is InvalidDataException or IOException or ArgumentException) { return null; }
        foreach (var pointer in view.Components)
        {
            var component = catalog.Resolve(pointer, gameObject.File);
            if (component is null || component.ClassId != (int)ClassId.MonoBehaviour) continue;
            MonoBehaviourView mb;
            try { mb = MonoBehaviourView.Read(component, ct); }
            catch (Exception ex) when (ex is InvalidDataException or IOException or ArgumentException) { continue; }
            if (ResolveMbScript(catalog, component, mb, scripts, ct)?.FullName == type) return component;
        }

        return null;
    }

    private static AssetEntry? FindTransform(AssetCatalog catalog, AssetEntry gameObject, CancellationToken ct)
    {
        GameObjectView view;
        try { view = GameObjectView.Read(gameObject, ct); }
        catch (Exception ex) when (ex is InvalidDataException or IOException or ArgumentException) { return null; }
        foreach (var pointer in view.Components)
        {
            var component = catalog.Resolve(pointer, gameObject.File);
            if (component is not null &&
                (component.ClassId == (int)ClassId.Transform ||
                 component.ClassId == (int)ClassId.RectTransform))
            {
                return component;
            }
        }

        return null;
    }

    private static MonoScriptInfo? ResolveMbScript(AssetCatalog catalog, AssetEntry entry,
        MonoBehaviourView view, Dictionary<(AssetFile, long), MonoScriptInfo?> scripts, CancellationToken ct)
    {
        var key = (entry.File, entry.PathId);
        if (scripts.TryGetValue(key, out var cached)) return cached;
        MonoScriptInfo? script = null;
        var scriptEntry = catalog.Resolve(view.Script, entry.File);
        if (scriptEntry is not null)
        {
            try { script = MonoScriptView.Read(scriptEntry); }
            catch (Exception ex) when (ex is InvalidDataException or IOException or ArgumentException) { }
        }

        scripts[key] = script;
        return script;
    }

    private static Live2DModel? ReadModel(AssetCatalog catalog, IReadOnlyList<Live2DObject> group,
        Live2DFileIndex files, DiagnosticBag diagnostics, bool preferOriginalAssets, CancellationToken ct)
    {
        // One pass groups components by script type; the rest of model assembly previously walked
        // the group once per looked-up type (nine full scans).
        var byType = new Dictionary<string, List<Live2DObject>>(StringComparer.Ordinal);
        foreach (var value in group)
        {
            if (!byType.TryGetValue(value.Type, out var list)) byType.Add(value.Type, list = []);
            list.Add(value);
        }
        static IEnumerable<Live2DObject> Of(Dictionary<string, List<Live2DObject>> map, string type)
            => map.TryGetValue(type, out var list) ? list : [];
        static Live2DObject? First(Dictionary<string, List<Live2DObject>> map, string type)
            => map.TryGetValue(type, out var list) && list.Count > 0 ? list[0] : null;

        var modelObject = First(byType, "Live2D.Cubism.Core.CubismModel")
            ?? throw new InvalidDataException("CubismModel component is missing.");
        var mocPointer = ReadModelMoc(modelObject, ct);
        var mocEntry = catalog.Resolve(mocPointer, modelObject.Entry.File)
            ?? throw new InvalidDataException("CubismMoc reference is unresolved.");
        var moc = ReadMoc(mocEntry, ct);
        if (!moc.Bytes.AsSpan(0, Math.Min(4, moc.Bytes.Length)).SequenceEqual("MOC3"u8))
            throw new InvalidDataException("CubismMoc payload does not start with MOC3.");
        var mocVersion = moc.Bytes.Length >= 5 ? moc.Bytes[4] : 0;
        var modelName = string.IsNullOrWhiteSpace(moc.Name) ? mocEntry.Name : moc.Name;
        if (string.IsNullOrWhiteSpace(modelName)) modelName = "live2d-model";
        var textures = new List<Live2DTexture>();
        var seenTextures = new HashSet<(AssetFile, long)>();
        void AddTexture(AssetEntry? textureEntry)
        {
            if (textureEntry is null || textureEntry.ClassId != (int)ClassId.Texture2D) return;
            var texture = Texture2DView.Read(textureEntry);
            if (texture.Info.Width <= 1 || texture.Info.Height <= 1)
            {
                // A 1x1 texture is legal (Live2D uses tiny placeholders); never drop it silently.
                diagnostics.Warning(
                    $"Live2D texture '{texture.Info.Name}' is {texture.Info.Width}x{texture.Info.Height}; it is retained but may not render.",
                    textureEntry.File.DisplayPath, textureEntry.Info.DataOffset);
            }
            if (seenTextures.Add((textureEntry.File, textureEntry.PathId)))
                textures.Add(new(textureEntry, texture.Info.Name));
        }

        var renderController = First(byType, "Live2D.Cubism.Rendering.CubismRenderController");
        if (renderController is not null)
        {
            foreach (var rendererPointer in ReadRenderController(renderController, ct))
            {
                ct.ThrowIfCancellationRequested();
                var rendererEntry = catalog.Resolve(rendererPointer, renderController.Entry.File);
                if (rendererEntry is null) continue;
                AddTexture(ResolveRendererTexture(catalog, rendererEntry, ct));
            }
        }

        // Cubism 3/4 do not serialize a renderer array on the controller; each drawable owns a
        // CubismRenderer component under the model. Reading that component is layout-versioning
        // independent because the payload size selects the known _mainTexture offset.
        foreach (var renderer in Of(byType, "Live2D.Cubism.Rendering.CubismRenderer"))
        {
            ct.ThrowIfCancellationRequested();
            AddTexture(ResolveRendererTexture(catalog, renderer.Entry, ct));
        }
        var motions = new List<Live2DMotion>();
        var fadeController = First(byType, "Live2D.Cubism.Framework.MotionFade.CubismFadeController");
        if (fadeController is not null)
        {
            var listPointer = ReadFirstPptr(fadeController, ct);
            var listEntry = catalog.Resolve(listPointer, fadeController.Entry.File);
            if (listEntry is not null)
            {
                var motionPointers = ReadFadeList(listEntry, ct);
                foreach (var pointer in motionPointers)
                {
                    var motionEntry = catalog.Resolve(pointer, listEntry.File);
                    if (motionEntry is not null) motions.Add(ReadMotion(motionEntry, mocVersion, ct));
                }
            }
        }
        var expressions = new List<Live2DExpression>();
        var expressionController = First(byType, "Live2D.Cubism.Framework.Expression.CubismExpressionController");
        if (expressionController is not null)
        {
            var listPointer = ReadFirstPptr(expressionController, ct);
            var listEntry = catalog.Resolve(listPointer, expressionController.Entry.File);
            if (listEntry is not null)
            {
                var expressionPointers = ReadExpressionList(listEntry, ct);
                foreach (var pointer in expressionPointers)
                {
                    var expressionEntry = catalog.Resolve(pointer, listEntry.File);
                    if (expressionEntry is not null) expressions.Add(ReadExpression(expressionEntry, ct));
                }
            }
        }
        var parameters = Of(byType, "Live2D.Cubism.Framework.CubismDisplayInfoParameterName")
            .Select(value => ReadNameComponent(value)).OfType<(string Id, string Name)>().ToArray();
        var parts = Of(byType, "Live2D.Cubism.Framework.CubismDisplayInfoPartName")
            .Select(value => ReadNameComponent(value)).OfType<(string Id, string Name)>().ToArray();
        var eyeBlink = Of(byType, "Live2D.Cubism.Framework.CubismEyeBlinkParameter")
            .Select(value => value.View.GameObject).Distinct().Select(value => ResolveGameObjectName(catalog, value, modelObject.Entry.File))
            .Where(static value => !string.IsNullOrEmpty(value)).ToArray();
        var hitAreas = Of(byType, "Live2D.Cubism.Framework.CubismHitDrawable")
            .Select(value => ReadHitDrawable(value)).Where(static value => !string.IsNullOrEmpty(value)).ToArray();
        var pose = First(byType, "Live2D.Cubism.Framework.Pose.CubismPoseController");
        IReadOnlyList<Live2DPosePart>[]? poseGroups = null;
        try { poseGroups = BuildPoseGroups(group, ct); }
        catch (Exception ex) when (ex is InvalidDataException or IOException or NotSupportedException or
            ArgumentException or OverflowException)
        {
            diagnostics.Warning($"Live2D pose3 data was not exported: {ex.Message}",
                modelObject.Entry.File.DisplayPath, modelObject.Entry.Info.DataOffset);
        }
        var physics = First(byType, "Live2D.Cubism.Framework.Physics.CubismPhysicsController");
        Live2DPhysics? physicsData = null;
        string? physicsError = null;
        if (physics is not null)
        {
            try { physicsData = ReadPhysics(physics.Entry, ct); }
            catch (Exception ex) when (ex is InvalidDataException or IOException or NotSupportedException or
                ArgumentException or OverflowException)
            {
                physicsError = ex.Message;
            }
        }
        var original = preferOriginalAssets ? FindOriginalModel3(files, modelName, moc.Name, mocEntry, ct) : null;
        if (physicsError is not null)
            diagnostics.Warning($"Live2D physics3 data was not exported: {physicsError}", physics!.Entry.File.DisplayPath,
                physics.Entry.Info.DataOffset);
        return new(modelName, mocEntry, moc.Bytes, textures, motions, expressions, parameters, parts, eyeBlink,
            hitAreas, poseGroups, pose?.Entry, physics?.Entry, physicsData, physicsError, original);
    }

    private static Live2DOriginalModel? FindOriginalModel3(Live2DFileIndex files, string modelName,
        string mocName, AssetEntry mocEntry, CancellationToken ct)
    {
        foreach (var candidate in files.Model3Candidates
                     .OrderBy(entry => ReferenceEquals(entry.File, mocEntry.File) ? 0 : 1)
                     .ThenBy(entry => entry.File.DisplayPath, StringComparer.OrdinalIgnoreCase)
                     .ThenBy(entry => entry.PathId))
        {
            ct.ThrowIfCancellationRequested();
            string json;
            JsonDocument document;
            try
            {
                json = TextAssetView.Read(candidate, ct).ReadText();
                document = JsonDocument.Parse(json);
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException or ArgumentException or JsonException)
            {
                continue;
            }

            using (document)
            {
                if (!document.RootElement.TryGetProperty("FileReferences", out var references) ||
                    references.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var mocReference = GetString(references, "Moc");
                if (mocReference is null || !MatchesMocReference(mocReference, modelName, mocName, mocEntry.Name))
                    continue;

                var textReferences = new List<Live2DTextReference>();
                ReadMotionReferences(references, candidate, files, textReferences);
                ReadExpressionReferences(references, candidate, files, textReferences);
                ReadSingleReference(references, "DisplayInfo", Live2DReferenceKind.DisplayInfo, 0, candidate,
                    files, textReferences);
                ReadSingleReference(references, "Physics", Live2DReferenceKind.Physics, 0, candidate,
                    files, textReferences);
                ReadSingleReference(references, "Pose", Live2DReferenceKind.Pose, 0, candidate,
                    files, textReferences);

                return new Live2DOriginalModel(candidate, json, mocReference,
                    ReadStringArray(references, "Textures"), textReferences);
            }
        }

        return null;
    }

    private static void ReadMotionReferences(JsonElement references, AssetEntry owner,
        Live2DFileIndex files, List<Live2DTextReference> output)
    {
        if (!references.TryGetProperty("Motions", out var motions) || motions.ValueKind != JsonValueKind.Object)
            return;
        var index = 0;
        foreach (var group in motions.EnumerateObject())
        {
            if (group.Value.ValueKind != JsonValueKind.Array) continue;
            foreach (var item in group.Value.EnumerateArray())
            {
                var path = item.ValueKind == JsonValueKind.Object ? GetString(item, "File") : null;
                if (path is null) continue;
                output.Add(new Live2DTextReference(path, Live2DReferenceKind.Motion, index++,
                    files.FindText(path, owner.File)));
            }
        }
    }

    private static void ReadExpressionReferences(JsonElement references, AssetEntry owner,
        Live2DFileIndex files, List<Live2DTextReference> output)
    {
        if (!references.TryGetProperty("Expressions", out var expressions) ||
            expressions.ValueKind != JsonValueKind.Array)
        {
            return;
        }

        var index = 0;
        foreach (var item in expressions.EnumerateArray())
        {
            var path = item.ValueKind == JsonValueKind.Object ? GetString(item, "File") : null;
            if (path is null) continue;
            output.Add(new Live2DTextReference(path, Live2DReferenceKind.Expression, index++,
                files.FindText(path, owner.File)));
        }
    }

    private static void ReadSingleReference(JsonElement references, string property,
        Live2DReferenceKind kind, int index, AssetEntry owner, Live2DFileIndex files,
        List<Live2DTextReference> output)
    {
        var path = GetString(references, property);
        if (path is null) return;
        output.Add(new Live2DTextReference(path, kind, index, files.FindText(path, owner.File)));
    }

    private static string? GetString(JsonElement element, string property)
        => element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static List<string> ReadStringArray(JsonElement element, string property)
    {
        if (!element.TryGetProperty(property, out var value) || value.ValueKind != JsonValueKind.Array)
            return [];
        var result = new List<string>();
        foreach (var item in value.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String && item.GetString() is { Length: > 0 } text)
                result.Add(text);
        }

        return result;
    }

    private static bool MatchesMocReference(string reference, string modelName, string mocName,
        string mocEntryName)
        => string.Equals(NormalizeStem(reference), NormalizeStem(modelName), StringComparison.OrdinalIgnoreCase) ||
           string.Equals(NormalizeStem(reference), NormalizeStem(mocName), StringComparison.OrdinalIgnoreCase) ||
           string.Equals(NormalizeStem(reference), NormalizeStem(mocEntryName), StringComparison.OrdinalIgnoreCase);

    private static string NormalizeStem(string value)
    {
        var name = Path.GetFileName(value.Replace('\\', '/').Trim());
        foreach (var suffix in new[] { ".json", ".moc3", ".model3", ".cdi3", ".physics3", ".pose3",
                     ".motion3", ".exp3" })
        {
            if (name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                name = name[..^suffix.Length];
                break;
            }
        }

        return name;
    }

    private static string GameObjectName(AssetEntry entry)
    {
        try { return GameObjectView.ReadName(entry); }
        catch (Exception ex) when (ex is InvalidDataException or IOException or ArgumentException) { return entry.Name; }
    }

    private static bool IsDescendant(AssetCatalog catalog, AssetEntry candidate, AssetEntry root, CancellationToken ct)
    {
        if (ReferenceEquals(candidate.File, root.File) && candidate.PathId == root.PathId) return true;
        try
        {
            var go = GameObjectView.Read(candidate, ct);
            PPtr? transformPointer = null;
            foreach (var pointer in go.Components)
            {
                var component = catalog.Resolve(pointer, candidate.File);
                if (component is null) continue;
                if (component.ClassId is (int)ClassId.Transform or (int)ClassId.RectTransform)
                { transformPointer = pointer; break; }
            }
            var seen = new HashSet<(AssetFile, long)>();
            while (transformPointer is { } pointer)
            {
                ct.ThrowIfCancellationRequested();
                var transformEntry = catalog.Resolve(pointer, candidate.File);
                if (transformEntry is null || !seen.Add((transformEntry.File, transformEntry.PathId))) break;
                var transform = TransformView.Read(transformEntry, ct);
                var parentGo = catalog.Resolve(transform.GameObject, transformEntry.File);
                if (parentGo is not null && ReferenceEquals(parentGo.File, root.File) && parentGo.PathId == root.PathId)
                    return true;
                transformPointer = transform.Father.IsNull ? null : transform.Father;
                candidate = transformEntry;
                if (transform.Father.IsNull) break;
                // Father points to a Transform; next loop resolves it using the same file.
                candidate = transformEntry;
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or ArgumentException) { }
        return false;
    }

    private static List<Live2DObject> Descendants(HierarchyPlan hierarchy, AssetEntry gameObject,
        Dictionary<HierarchyNode, List<Live2DObject>> byNode)
    {
        var root = hierarchy.GetNode(gameObject);
        if (root is null) return [];
        var result = new List<Live2DObject>();
        var stack = new Stack<HierarchyNode>();
        stack.Push(root);
        while (stack.TryPop(out var node))
        {
            if (byNode.TryGetValue(node, out var values)) result.AddRange(values);
            for (var i = node.Children.Count - 1; i >= 0; i--) stack.Push(node.Children[i]);
        }
        return result;
    }

    private static string ResolveGameObjectName(AssetCatalog catalog, PPtr pointer, AssetFile owner)
    {
        var entry = catalog.Resolve(pointer, owner);
        if (entry is null) return string.Empty;
        try { return GameObjectView.ReadName(entry); }
        catch (Exception ex) when (ex is InvalidDataException or IOException or ArgumentException) { return entry.Name; }
    }

    private static PPtr ReadModelMoc(Live2DObject value, CancellationToken ct)
        => WithPayload(value, cursor =>
        {
            var pointer = PPtr.Read(ref cursor, value.Entry.File.Index.Header.Version);
            // Cubism 4 SDKs serialize only m_Moc. Later SDKs append
            // _isOverriddenParameterRepeat (bool + alignment). Keep both layouts exact.
            if (cursor.Remaining == 4) cursor.Skip(4);
            EnsureConsumed(cursor, value.Entry, "CubismModel");
            return pointer;
        }, ct);

    private static (byte[] Bytes, string Name) ReadMoc(AssetEntry entry, CancellationToken ct)
    {
        var view = MonoBehaviourView.Read(entry, ct);
        using var source = entry.Open();
        var cursor = CreateCursor(source, view, entry);
        var count = cursor.ReadCount(1);
        var bytes = cursor.ReadBytes(count);
        EnsureConsumed(cursor, entry, "CubismMoc");
        return (bytes, string.IsNullOrWhiteSpace(view.Name) ? entry.Name : view.Name);
    }

    private static PPtr[] ReadRenderController(Live2DObject value, CancellationToken ct)
        => WithPayload(value, cursor =>
        {
            // Cubism 3 = 60 bytes and Cubism 4 = 124 bytes; both keep renderers as child
            // components. Cubism 5 appends the _renderers array after the 124 fixed bytes.
            if (cursor.Remaining is 60 or 124)
            {
                cursor.Skip(cursor.Remaining);
                return [];
            }

            if (cursor.Remaining < 124)
            {
                throw new InvalidDataException(
                    $"CubismRenderController '{value.Entry.Name}' has {cursor.Remaining} payload bytes; no known layout matches.");
            }

            cursor.Skip(124);
            var count = cursor.ReadCount(12);
            var result = new PPtr[count];
            for (var i = 0; i < count; i++) result[i] = PPtr.Read(ref cursor, value.Entry.File.Index.Header.Version);
            return result;
        }, ct);

    private static AssetEntry? ResolveRendererTexture(AssetCatalog catalog, AssetEntry entry,
        CancellationToken ct)
    {
        var view = MonoBehaviourView.Read(entry, ct);
        using var source = entry.Open();
        var payloadLength = source.Length - view.PayloadOffset;
        // Deterministic known layouts, selected only by the exact payload size. Cubism 3 = 52
        // bytes with _mainTexture at 20; Cubism 4 (colors, no renderer array) = 92 with it at 56;
        // the Cubism 5 layout used by the released v0.1.0 sample has it at 60.
        var offset = payloadLength switch
        {
            52 => 20,
            92 => 56,
            _ => 60,
        };
        if (offset + 12 > payloadLength)
        {
            throw new InvalidDataException(
                $"CubismRenderer '{entry.Name}' has {payloadLength} payload bytes; no known layout contains _mainTexture.");
        }

        var cursor = CreateCursor(source, view, entry);
        cursor.Skip(offset);
        var pointer = PPtr.Read(ref cursor, entry.File.Index.Header.Version);
        var resolved = catalog.Resolve(pointer, entry.File);
        return resolved is not null && resolved.ClassId == (int)ClassId.Texture2D ? resolved : null;
    }

    private static PPtr[] ReadFadeList(AssetEntry entry, CancellationToken ct)
    {
        var view = MonoBehaviourView.Read(entry, ct);
        using var source = entry.Open();
        var cursor = CreateCursor(source, view, entry);
        var ids = cursor.ReadCount(4);
        cursor.Skip((long)ids * 4);
        var count = cursor.ReadCount(12);
        var result = new PPtr[count];
        for (var i = 0; i < count; i++) result[i] = PPtr.Read(ref cursor, entry.File.Index.Header.Version);
        EnsureConsumed(cursor, entry, "CubismFadeMotionList");
        return result;
    }

    private static PPtr[] ReadExpressionList(AssetEntry entry, CancellationToken ct)
    {
        var view = MonoBehaviourView.Read(entry, ct);
        using var source = entry.Open();
        var cursor = CreateCursor(source, view, entry);
        var count = cursor.ReadCount(12);
        var result = new PPtr[count];
        for (var i = 0; i < count; i++) result[i] = PPtr.Read(ref cursor, entry.File.Index.Header.Version);
        EnsureConsumed(cursor, entry, "CubismExpressionList");
        return result;
    }

    private static Live2DMotion ReadMotion(AssetEntry entry, int mocVersion, CancellationToken ct)
    {
        // MOC3 version 3 is produced by the Cubism 3 SDK, whose fade data has no
        // ModelFadeInTime/ModelFadeOutTime. Version 4+ (Cubism 4/5) adds both fields.
        return ReadMotionLayout(entry, hasModelFadeTimes: mocVersion >= 4, ct);
    }

    private static Live2DMotion ReadMotionLayout(AssetEntry entry, bool hasModelFadeTimes, CancellationToken ct)
    {
        var view = MonoBehaviourView.Read(entry, ct);
        using var source = entry.Open();
        var cursor = CreateCursor(source, view, entry);
        var motionName = cursor.ReadAlignedString();
        var modelFadeIn = hasModelFadeTimes ? cursor.ReadSingle() : 0;
        var modelFadeOut = hasModelFadeTimes ? cursor.ReadSingle() : 0;
        var fadeIn = cursor.ReadSingle();
        var fadeOut = cursor.ReadSingle();
        var idCount = cursor.ReadCount(4);
        var ids = new List<string>(idCount);
        for (var i = 0; i < idCount; i++) ids.Add(cursor.ReadAlignedString());
        var curveCount = cursor.ReadCount(4);
        var curves = new List<Live2DKeyframe[]>(curveCount);
        for (var i = 0; i < curveCount; i++)
        {
            var keyCount = cursor.ReadCount(28);
            var keys = new Live2DKeyframe[keyCount];
            for (var k = 0; k < keyCount; k++)
                keys[k] = new(cursor.ReadSingle(), cursor.ReadSingle(), cursor.ReadSingle(), cursor.ReadSingle(),
                    cursor.ReadInt32(), cursor.ReadSingle(), cursor.ReadSingle());
            cursor.Skip(12); // pre/post infinity + rotation order
            curves.Add(keys);
        }
        var fadeInCount = cursor.ReadCount(4);
        for (var i = 0; i < fadeInCount; i++) cursor.Skip(4);
        var fadeOutCount = cursor.ReadCount(4);
        for (var i = 0; i < fadeOutCount; i++) cursor.Skip(4);
        var length = cursor.ReadSingle();
        EnsureConsumed(cursor, entry, "CubismFadeMotionData");
        return new(motionName, modelFadeIn, modelFadeOut, fadeIn, fadeOut, ids, curves, length);
    }

    private static Live2DExpression ReadExpression(AssetEntry entry, CancellationToken ct)
    {
        var view = MonoBehaviourView.Read(entry, ct);
        using var source = entry.Open();
        var cursor = CreateCursor(source, view, entry);
        var expressionName = string.IsNullOrWhiteSpace(view.Name) ? entry.Name : view.Name;
        var type = cursor.ReadAlignedString();
        var fadeIn = cursor.ReadSingle();
        var fadeOut = cursor.ReadSingle();
        var count = cursor.ReadCount(1);
        var parameters = new List<Live2DExpressionParameter>(count);
        for (var i = 0; i < count; i++)
        {
            var id = cursor.ReadAlignedString();
            var value = cursor.ReadSingle();
            var blend = cursor.ReadInt32();
            parameters.Add(new(id, value, blend));
        }
        EnsureConsumed(cursor, entry, "CubismExpressionData");
        return new(expressionName, type, fadeIn, fadeOut, parameters);
    }

    private static (string Id, string Name)? ReadNameComponent(Live2DObject value)
    {
        var id = value.GameObjectKey is null ? string.Empty : GameObjectName(value.GameObjectKey);
        using var source = value.Entry.Open();
        var cursor = CreateCursor(source, value.View, value.Entry);
        var name = cursor.ReadAlignedString();
        cursor.ReadAlignedString(); // display name
        EnsureConsumed(cursor, value.Entry, value.Type);
        return string.IsNullOrEmpty(id) ? null : new(id, name);
    }

    private static string ReadHitDrawable(Live2DObject value)
    {
        using var source = value.Entry.Open();
        var cursor = CreateCursor(source, value.View, value.Entry);
        var name = cursor.ReadAlignedString();
        EnsureConsumed(cursor, value.Entry, value.Type);
        return string.IsNullOrEmpty(name) && value.GameObjectKey is not null ? GameObjectName(value.GameObjectKey) : name;
    }

    private static IReadOnlyList<Live2DPosePart>[]? BuildPoseGroups(
        IReadOnlyList<Live2DObject> group, CancellationToken ct)
    {
        var parts = new List<Live2DPosePart>();
        foreach (var value in group)
        {
            if (value.Type != "Live2D.Cubism.Framework.Pose.CubismPosePart" || value.GameObjectKey is null) continue;
            ct.ThrowIfCancellationRequested();
            parts.Add(ReadPosePart(value, ct));
        }
        if (parts.Count == 0) return null;
        return parts.Where(static part => part.GroupIndex >= 0 && part.PartIndex >= 0)
            .GroupBy(static part => part.GroupIndex)
            .OrderBy(static groupByIndex => groupByIndex.Key)
            .Select(static groupByIndex => (IReadOnlyList<Live2DPosePart>)groupByIndex
                .OrderBy(static part => part.PartIndex).ToArray())
            .ToArray();
    }

    private static Live2DPosePart ReadPosePart(Live2DObject value, CancellationToken ct)
        => WithPayload(value, cursor =>
        {
            var groupIndex = cursor.ReadInt32();
            var partIndex = cursor.ReadInt32();
            var count = cursor.ReadCount(4);
            var links = new string[count];
            for (var i = 0; i < count; i++) links[i] = cursor.ReadAlignedString();
            EnsureConsumed(cursor, value.Entry, value.Type);
            return new Live2DPosePart(groupIndex, partIndex, GameObjectName(value.GameObjectKey!), links);
        }, ct);

    private static PPtr ReadFirstPptr(Live2DObject value, CancellationToken ct)
        => WithPayload(value, cursor => PPtr.Read(ref cursor, value.Entry.File.Index.Header.Version), ct);

    private static T WithPayload<T>(Live2DObject value, Func<SourceCursor, T> read, CancellationToken ct)
    {
        using var source = value.Entry.Open();
        var cursor = CreateCursor(source, value.View, value.Entry);
        ct.ThrowIfCancellationRequested();
        return read(cursor);
    }

    private static SourceCursor CreateCursor(IRandomAccessSource source, MonoBehaviourView view, AssetEntry entry)
    {
        var order = entry.File.Index.Header.Endianess == 0 ? ByteOrder.LittleEndian : ByteOrder.BigEndian;
        return new SourceCursor(source, view.PayloadOffset, source.Length - view.PayloadOffset, order,
            bufferSize: (int)Math.Min(1 << 16, source.Length));
    }

    private static void EnsureConsumed(SourceCursor cursor, AssetEntry entry, string type)
    {
        if (cursor.Remaining != 0)
            throw new InvalidDataException($"{type} '{entry.Name}' layout leaves {cursor.Remaining} bytes at 0x{cursor.Position:X}.");
    }

    private sealed class Live2DFileIndex
    {
        private readonly Dictionary<string, List<AssetEntry>> _textAssets;
        private readonly Dictionary<string, List<AssetEntry>> _textures;
        private IReadOnlyList<AssetEntry>? _model3Candidates;

        private Live2DFileIndex(Dictionary<string, List<AssetEntry>> textAssets,
            Dictionary<string, List<AssetEntry>> textures)
        {
            _textAssets = textAssets;
            _textures = textures;
        }

        /// <summary>Built once: model discovery queries this for every model in the batch.</summary>
        public IReadOnlyList<AssetEntry> Model3Candidates => _model3Candidates ??=
            _textAssets
                .Where(static pair => pair.Key.EndsWith(".model3", StringComparison.OrdinalIgnoreCase))
                .SelectMany(static pair => pair.Value)
                .Distinct()
                .ToArray();

        public static Live2DFileIndex Build(AssetCatalog catalog, CancellationToken ct)
        {
            var textAssets = new Dictionary<string, List<AssetEntry>>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in catalog.OfClass((int)ClassId.TextAsset))
            {
                ct.ThrowIfCancellationRequested();
                Add(textAssets, ReferenceKey(entry.Name), entry);
            }

            var textures = new Dictionary<string, List<AssetEntry>>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in catalog.OfClass((int)ClassId.Texture2D))
            {
                ct.ThrowIfCancellationRequested();
                Add(textures, TextureKey(entry.Name), entry);
            }

            return new Live2DFileIndex(textAssets, textures);
        }

        public AssetEntry? FindText(string reference, AssetFile owner)
            => Pick(_textAssets, ReferenceKey(reference), owner);

        public AssetEntry? FindTexture(string reference, AssetFile owner, out bool ambiguous)
        {
            ambiguous = false;
            if (!_textures.TryGetValue(TextureKey(reference), out var values) || values.Count == 0)
                return null;

            // The model3 path is the game's explicit texture name. The only stable Unity-side
            // anchors are the same SerializedFile or the same container path. If both leave more
            // than one candidate, there is no reliable link and we report it instead of guessing.
            var sameFile = values.Where(value => ReferenceEquals(value.File, owner)).ToArray();
            if (sameFile.Length == 1) return sameFile[0];
            if (sameFile.Length > 1)
            {
                ambiguous = true;
                return null;
            }

            var container = owner.ContainerPath;
            if (!string.IsNullOrEmpty(container))
            {
                var sameContainer = values.Where(value =>
                    string.Equals(value.File.ContainerPath, container, StringComparison.OrdinalIgnoreCase)).ToArray();
                if (sameContainer.Length == 1) return sameContainer[0];
                if (sameContainer.Length > 1) ambiguous = true;
            }
            else
            {
                ambiguous = true;
            }

            return null;
        }

        private static AssetEntry? Pick(Dictionary<string, List<AssetEntry>> index, string key,
            AssetFile owner)
        {
            if (!index.TryGetValue(key, out var values) || values.Count == 0) return null;
            foreach (var value in values)
                if (ReferenceEquals(value.File, owner)) return value;
            var container = owner.ContainerPath;
            if (!string.IsNullOrEmpty(container))
            {
                foreach (var value in values)
                    if (string.Equals(value.File.ContainerPath, container, StringComparison.OrdinalIgnoreCase))
                        return value;
            }

            return values[0];
        }

        private static void Add(Dictionary<string, List<AssetEntry>> index, string key, AssetEntry entry)
        {
            if (key.Length == 0) return;
            if (!index.TryGetValue(key, out var values)) index.Add(key, values = []);
            if (!values.Contains(entry)) values.Add(entry);
        }

        private static string ReferenceKey(string value)
        {
            var leaf = Path.GetFileName(value.Replace('\\', '/').Trim());
            if (leaf.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) leaf = leaf[..^5];
            return leaf;
        }

        private static string TextureKey(string value)
        {
            var leaf = Path.GetFileName(value.Replace('\\', '/').Trim());
            foreach (var suffix in new[] { ".png", ".jpg", ".jpeg", ".webp", ".tga", ".bmp" })
            {
                if (leaf.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                {
                    leaf = leaf[..^suffix.Length];
                    break;
                }
            }

            return leaf;
        }
    }

    private enum Live2DReferenceKind
    {
        Motion,
        Expression,
        DisplayInfo,
        Physics,
        Pose,
    }

    private sealed record Live2DTextReference(string Path, Live2DReferenceKind Kind, int Index,
        AssetEntry? Entry);

    private sealed record Live2DOriginalModel(AssetEntry Model3Entry, string Json, string MocPath,
        IReadOnlyList<string> Textures, IReadOnlyList<Live2DTextReference> TextReferences);

    private sealed record Live2DPosePart(int GroupIndex, int PartIndex, string Id, IReadOnlyList<string> Link);
    private sealed record Live2DObject(AssetEntry Entry, MonoBehaviourView View, string Type, AssetEntry? GameObjectKey);
    private sealed record Live2DMoc(byte[] Bytes, string Name);
    private sealed record Live2DTexture(AssetEntry Entry, string Name);
    private sealed record Live2DKeyframe(float Time, float Value, float InSlope, float OutSlope,
        int WeightedMode, float InWeight, float OutWeight);
    private sealed record Live2DMotion(string MotionName, float ModelFadeIn, float ModelFadeOut, float FadeIn,
        float FadeOut, IReadOnlyList<string> ParameterIds, IReadOnlyList<Live2DKeyframe[]> Curves, float MotionLength);
    private sealed record Live2DExpressionParameter(string Id, float Value, int Blend);
    private sealed record Live2DExpression(string Name, string Type, float FadeIn, float FadeOut,
        IReadOnlyList<Live2DExpressionParameter> Parameters);
    private sealed record Live2DModel(string Name, AssetEntry MocEntry, byte[] MocBytes,
        IReadOnlyList<Live2DTexture> Textures, IReadOnlyList<Live2DMotion> Motions,
        IReadOnlyList<Live2DExpression> Expressions, IReadOnlyList<(string Id, string Name)> Parameters,
        IReadOnlyList<(string Id, string Name)> Parts, IReadOnlyList<string> EyeBlink, IReadOnlyList<string> HitAreas,
        IReadOnlyList<IReadOnlyList<Live2DPosePart>>? Pose, AssetEntry? PoseEntry, AssetEntry? PhysicsEntry,
        Live2DPhysics? Physics, string? PhysicsError, Live2DOriginalModel? OriginalModel3);
    private sealed record Live2DGraph(IReadOnlyList<Live2DModel> Models, Live2DFileIndex Files);
    private sealed record Live2DPhysics(float GravityX, float GravityY, float WindX, float WindY, float Fps,
        IReadOnlyList<Live2DSubRig> SubRigs);
    private sealed record Live2DSubRig(string Name, IReadOnlyList<Live2DPhysicsInput> Inputs,
        IReadOnlyList<Live2DPhysicsOutput> Outputs, IReadOnlyList<Live2DParticle> Particles,
        Live2DNormalization Position, Live2DNormalization Angle);
    private sealed record Live2DPhysicsInput(string SourceId, float TranslationX, float TranslationY,
        float AngleScale, float Weight, int SourceComponent, bool Inverted);
    private sealed record Live2DPhysicsOutput(string DestinationId, int ParticleIndex, float TranslationX,
        float TranslationY, float AngleScale, float Weight, int SourceComponent, bool Inverted);
    private sealed record Live2DParticle(float X, float Y, float Mobility, float Delay, float Acceleration, float Radius);
    private sealed record Live2DNormalization(float Minimum, float Default, float Maximum);
}
