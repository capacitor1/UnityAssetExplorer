using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.Json;
using UnityAssetExplorer.Core.Assets.Common;
using UnityAssetExplorer.Core.Assets.Common.Managed;
using UnityAssetExplorer.Core.Assets.Material;
using UnityAssetExplorer.Core.Assets.MonoBehaviour;
using UnityAssetExplorer.Core.Assets.MonoScript;
using UnityAssetExplorer.Core.Assets.TextAsset;
using UnityAssetExplorer.Core.Assets.Texture2D;
using UnityAssetExplorer.Core.Diagnostics;
using UnityAssetExplorer.Core.Export;
using UnityAssetExplorer.Core.Formats.SerializedFile;
using UnityAssetExplorer.Core.Formats.TypeTree;
using UnityAssetExplorer.Core.IO;
using UnityAssetExplorer.Core.IO.Buffers;
using UnityAssetExplorer.Core.Session;

namespace UnityAssetExplorer.Core.Assets.Spine;

public sealed record SpineExportOptions(string OutputDirectory)
{
    /// <summary>Optional single-model filter for hosts/tests; null exports every discovered model.</summary>
    public string? ModelName { get; init; }

    /// <summary>Optional Managed assembly directory used to read non-standard inline atlas fields.</summary>
    public string? AssemblyDirectory { get; init; }

    /// <summary>When set, only selected SkeletonDataAsset MonoBehaviours are used as model roots.</summary>
    public IReadOnlyCollection<AssetEntry>? SelectedEntries { get; init; }

    /// <summary>Scan/export worker count; follows the host's Options parallelism setting.</summary>
    public int MaxDegreeOfParallelism { get; init; } = Environment.ProcessorCount;
}

public sealed record SpineModelSummary(string Name, string SkeletonPathId, string SkeletonFormat,
    int Atlases, int Textures, bool SkeletonFromInlineField);

public sealed record SpineExportResult(string Model, IReadOnlyList<string> Files, IReadOnlyList<string> Warnings);

public sealed record SpineExportSummary(IReadOnlyList<SpineExportResult> Models, IReadOnlyList<string> Warnings)
{
    public int ModelCount => Models.Count;
    public int FileCount => Models.Sum(static model => model.Files.Count);
}

public readonly record struct SpineProgress(int Completed, int Total, string? Model, string? Message);

/// <summary>
/// One-click Spine export built on Spine's serialized asset graph:
/// <c>SkeletonDataAsset.skeletonJSON</c> + <c>SkeletonDataAsset.atlasAssets[]</c> →
/// <c>AtlasAsset.atlasFile</c>. This is the same path the Spine runtime uses, so no filename,
/// extension or payload-sniffing heuristics decide which TextAssets are Spine resources.
/// Games that inline atlas/skeleton text in a MonoBehaviour are handled through the exact
/// TypeTree, or through the game's Managed assembly layout when the build omits TypeTree.
/// If neither layout is available, the model is reported as unsupported instead of guessed.
/// </summary>
public static class SpineExport
{
    private const string TypeDirectoryName = "Spine";

    public static IReadOnlyList<SpineModelSummary> Scan(AssetCatalog catalog, DiagnosticBag diagnostics,
        string? assemblyDirectory = null, CancellationToken cancellationToken = default)
    {
        using var context = new LayoutContext(assemblyDirectory, diagnostics);
        var graph = BuildGraph(catalog, context, null, Environment.ProcessorCount, diagnostics,
            cancellationToken);
        return graph.Models.Select(static model => new SpineModelSummary(
            model.Name,
            model.Skeleton.Key.PathId.ToString(CultureInfo.InvariantCulture),
            model.Binary ? "skel" : "json",
            model.Atlases.Count,
            model.PageCount,
            model.Skeleton.Inline)).ToArray();
    }

    public static SpineExportSummary Export(AssetCatalog catalog, SpineExportOptions options,
        DiagnosticBag diagnostics, IProgress<SpineProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.OutputDirectory);

        using var layoutContext = new LayoutContext(options.AssemblyDirectory, diagnostics);
        var graph = BuildGraph(catalog, layoutContext, options.SelectedEntries,
            options.MaxDegreeOfParallelism > 0 ? options.MaxDegreeOfParallelism : Environment.ProcessorCount,
            diagnostics, cancellationToken);
        var selected = (options.ModelName is null ? graph.Models :
            graph.Models.Where(model => string.Equals(model.Name, options.ModelName,
                StringComparison.OrdinalIgnoreCase))).ToArray();
        var writer = new ExportFileWriter(options.OutputDirectory);
        var textureIndex = TextureIndex.Build(catalog, cancellationToken);
        var reservedDirectories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var directories = new (string Relative, string Leaf)[selected.Length];
        for (var index = 0; index < selected.Length; index++)
        {
            var leaf = ExportPathPolicy.SanitizeSegment(selected[index].Name);
            if (leaf.Length == 0) leaf = "spine-model";
            var relative = ExportPathPolicy.UniqueDirectory(options.OutputDirectory,
                Path.Combine(TypeDirectoryName, leaf).Replace('\\', '/'), reservedDirectories);
            var slash = relative.LastIndexOf('/');
            directories[index] = (relative, slash < 0 ? relative : relative[(slash + 1)..]);
        }

        var results = new SpineExportResult?[selected.Length];
        var warnings = new List<string>(graph.Warnings);
        var degree = options.MaxDegreeOfParallelism > 0 ? options.MaxDegreeOfParallelism : Environment.ProcessorCount;
        var completed = 0;
        Parallel.For(0, selected.Length, new ParallelOptions
        {
            MaxDegreeOfParallelism = degree,
            CancellationToken = cancellationToken,
        }, index =>
        {
            var model = selected[index];
            var (relativeDirectory, _) = directories[index];
            progress?.Report(new(Volatile.Read(ref completed), selected.Length, model.Name, "Exporting Spine model"));
            var modelWarnings = new List<string>();
            var files = new List<string>();
            try
            {
                var skeletonBase = SkeletonBaseName(model.Skeleton.Name, model.Name);
                var skeletonName = skeletonBase + (model.Binary ? ".skel" : ".json");
                var skeletonResult = writer.Write(
                    Path.Combine(options.OutputDirectory, relativeDirectory, skeletonName),
                    temp => WriteSource(temp, model.Skeleton, cancellationToken), cancellationToken);
                files.Add(skeletonResult.Path);

                for (var atlasIndex = 0; atlasIndex < model.Atlases.Count; atlasIndex++)
                {
                    var atlas = model.Atlases[atlasIndex];
                    var atlasBase = AtlasBaseName(atlas.Text.Name, model.Name, atlasIndex);
                    var atlasName = atlasBase + ".atlas";
                    var atlasBytes = atlas.Bytes(cancellationToken);
                    var atlasResult = writer.Write(
                        Path.Combine(options.OutputDirectory, relativeDirectory, atlasName),
                        temp => File.WriteAllBytes(temp, atlasBytes), cancellationToken);
                    files.Add(atlasResult.Path);

                    var pageNames = SpineTextFormat.ReadAtlasPageNames(atlasBytes);
                    if (pageNames.Count == 0)
                    {
                        modelWarnings.Add($"Atlas '{atlas.Text.Name}' has no page image names.");
                        continue;
                    }

                    for (var pageIndex = 0; pageIndex < pageNames.Count; pageIndex++)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var page = pageNames[pageIndex];
                        var texture = pageIndex < atlas.PreferredTextures.Count
                            ? atlas.PreferredTextures[pageIndex]
                            : null;
                        texture ??= textureIndex.Find(page, atlas.Text.File, cancellationToken);
                        if (texture is null)
                        {
                            modelWarnings.Add($"Texture page '{page}' referenced by '{atlas.Text.Name}' was not found.");
                            continue;
                        }

                        var pagePath = SanitizePagePath(page, pageIndex);
                        var textureView = Texture2DView.Read(texture);
                        var textureResult = writer.Write(
                            Path.Combine(options.OutputDirectory, relativeDirectory, pagePath),
                            temp => textureView.ExportPng(temp), cancellationToken);
                        files.Add(textureResult.Path);
                    }
                }

                results[index] = new(model.Name, files, modelWarnings);
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException or NotSupportedException or
                ArgumentException or OverflowException)
            {
                var message = $"Spine model '{model.Name}' failed: {ex.Message}";
                diagnostics.Add(new Diagnostic(DiagnosticSeverity.Error, message,
                    model.Skeleton.File.DisplayPath, model.Skeleton.DataOffset,
                    model.Skeleton.Key.PathId, ex));
                results[index] = new(model.Name, files, [message]);
            }

            var done = Interlocked.Increment(ref completed);
            progress?.Report(new(done, selected.Length, model.Name, "Spine export complete"));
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
                diagnostics.Add(new Diagnostic(DiagnosticSeverity.Warning,
                    $"Spine export: {model.Name}: {warning}", model.Skeleton.File.DisplayPath,
                    model.Skeleton.DataOffset, model.Skeleton.Key.PathId));
            }
        }

        return new(results.OfType<SpineExportResult>().ToArray(), warnings);
    }

    private static SpineGraph BuildGraph(AssetCatalog catalog, LayoutContext layoutContext,
        IReadOnlyCollection<AssetEntry>? selectedEntries, int maxDegree, DiagnosticBag diagnostics,
        CancellationToken ct)
    {
        var warnings = new List<string>();
        var scripts = new ConcurrentDictionary<(AssetFile, long), Lazy<MonoScriptInfo?>>();
        var atlasData = new ConcurrentDictionary<(AssetFile, long), SpineAtlasAssetData>();
        var candidates = (selectedEntries is null
            ? catalog.OfClass((int)ClassId.MonoBehaviour)
            : selectedEntries.Where(static entry => entry.ClassId == (int)ClassId.MonoBehaviour)
                .DistinctBy(static entry => (entry.File, entry.PathId))).ToArray();
        var links = new SpineSkeletonDataLink?[candidates.Length];
        var scanWarnings = new string?[candidates.Length];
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
                return;
            }

            MonoScriptInfo? script;
            var key = (entry.File, entry.PathId);
            script = scripts.GetOrAdd(key, _ => new Lazy<MonoScriptInfo?>(() =>
            {
                try { return view.ResolveScript(catalog, entry.File); }
                catch (Exception ex) when (ex is InvalidDataException or IOException or ArgumentException)
                {
                    return null;
                }
            })).Value;

            if (script is null || !IsSkeletonDataAsset(script)) return;
            try
            {
                var data = ReadSkeletonData(entry, ct);
                if (data is not null) links[index] = new(entry, view, script, data);
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException or ArgumentException)
            {
                scanWarnings[index] = $"SkeletonDataAsset '{entry.Name}' could not be read: {ex.Message}";
            }
        });

        foreach (var warning in scanWarnings) if (warning is not null) warnings.Add(warning);
        var linkList = links.OfType<SpineSkeletonDataLink>().ToArray();
        var models = new SpineModel?[linkList.Length];
        var modelWarnings = new List<string>?[linkList.Length];
        Parallel.For(0, linkList.Length, new ParallelOptions
        {
            MaxDegreeOfParallelism = maxDegree,
            CancellationToken = ct,
        }, index =>
        {
            var link = linkList[index];
            var localWarnings = new List<string>();
            modelWarnings[index] = localWarnings;
            ct.ThrowIfCancellationRequested();
            var skeleton = ResolveSkeleton(catalog, link, layoutContext, diagnostics, ct);
            if (skeleton is null)
            {
                localWarnings.Add($"SkeletonDataAsset '{link.Entry.Name}' has no readable skeleton TextAsset.");
                return;
            }

            var atlases = new List<SpineAtlas>();
            var seenAtlases = new HashSet<SpineSourceKey>();
            foreach (var pointer in link.Data.AtlasAssets)
            {
                ct.ThrowIfCancellationRequested();
                if (pointer.IsNull) continue;
                var atlasEntry = catalog.Resolve(pointer, link.Entry.File);
                if (atlasEntry is null)
                {
                    localWarnings.Add($"SkeletonDataAsset '{link.Entry.Name}' has an unresolved AtlasAsset reference.");
                    continue;
                }

                var atlas = ResolveAtlas(catalog, atlasEntry, atlasData, layoutContext, diagnostics, ct);
                if (atlas is null)
                {
                    localWarnings.Add($"SkeletonDataAsset '{link.Entry.Name}' references an unreadable AtlasAsset '{atlasEntry.Name}'.");
                    continue;
                }

                if (seenAtlases.Add(atlas.Text.Key)) atlases.Add(atlas);
            }

            var pages = atlases.Sum(atlas => SpineTextFormat.ReadAtlasPageNames(atlas.Bytes(ct)).Count);
            models[index] = new SpineModel(SkeletonDataName(link.Entry.Name, skeleton.Name), skeleton,
                IsBinarySkeleton(skeleton, ct), atlases, pages);
            if (atlases.Count == 0)
                localWarnings.Add($"SkeletonDataAsset '{link.Entry.Name}' has no resolvable atlas.");
        });

        var usedSkeletons = new HashSet<SpineSourceKey>();
        var builtModels = new List<SpineModel>();
        for (var index = 0; index < models.Length; index++)
        {
            if (modelWarnings[index] is { } localWarnings) warnings.AddRange(localWarnings);
            if (models[index] is not { } model || !usedSkeletons.Add(model.Skeleton.Key)) continue;
            builtModels.Add(model);
        }

        var ordered = builtModels
            .OrderBy(static model => model.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(static model => model.Skeleton.Key.File.DisplayPath, StringComparer.OrdinalIgnoreCase)
            .ThenBy(static model => model.Skeleton.Key.PathId)
            .ToArray();
        return new SpineGraph(ordered, warnings);
    }

    private static SpineTextSource? ResolveSkeleton(AssetCatalog catalog, SpineSkeletonDataLink link,
        LayoutContext layouts, DiagnosticBag diagnostics, CancellationToken ct)
    {
        if (!link.Data.SkeletonJson.IsNull)
        {
            var entry = catalog.Resolve(link.Data.SkeletonJson, link.Entry.File);
            if (entry is not null && entry.ClassId == (int)ClassId.TextAsset)
            {
                var text = TextAssetView.Read(entry, ct);
                return new SpineTextSource(text.Name, entry.File, entry.PathId, 0, entry, null, false);
            }
        }

        var inline = TryReadInlineText(catalog, link.Entry, link.View, link.Script, layouts, diagnostics,
            SpineInlineKind.Skeleton, ct);
        if (inline is not null) return inline;
        diagnostics.Add(new Diagnostic(DiagnosticSeverity.Warning,
            "Spine SkeletonDataAsset has neither a TextAsset skeletonJSON nor an exact inline skeleton field.",
            link.Entry.File.DisplayPath, link.Entry.Info.DataOffset, link.Entry.PathId));
        return null;
    }

    private static SpineAtlas? ResolveAtlas(AssetCatalog catalog, AssetEntry atlasEntry,
        ConcurrentDictionary<(AssetFile, long), SpineAtlasAssetData> atlasData, LayoutContext layouts,
        DiagnosticBag diagnostics, CancellationToken ct)
    {
        if (atlasEntry.ClassId == (int)ClassId.TextAsset)
        {
            var text = TextAssetView.Read(atlasEntry, ct);
            return new SpineAtlas(new SpineTextSource(text.Name, atlasEntry.File, atlasEntry.PathId, 0,
                atlasEntry, null, false), []);
        }

        if (atlasEntry.ClassId != (int)ClassId.MonoBehaviour) return null;
        MonoBehaviourView view;
        try { view = MonoBehaviourView.Read(atlasEntry, ct); }
        catch (Exception ex) when (ex is InvalidDataException or IOException or ArgumentException)
        {
            return null;
        }

        MonoScriptInfo? script;
        try { script = view.ResolveScript(catalog, atlasEntry.File); }
        catch (Exception ex) when (ex is InvalidDataException or IOException or ArgumentException)
        {
            script = null;
        }

        if (script is not null)
        {
            foreach (var provider in catalog.InlineTextProviders)
            {
                if (!provider.TryRead(atlasEntry, script.FullName, "spine.atlasText", out var inlineText, ct) ||
                    string.IsNullOrEmpty(inlineText.Text))
                {
                    continue;
                }

                return new SpineAtlas(new SpineTextSource(atlasEntry.Name, atlasEntry.File, atlasEntry.PathId,
                    -1, null, Encoding.UTF8.GetBytes(inlineText.Text), true),
                    ResolveMaterialTextures(catalog, inlineText.MaterialReferences, atlasEntry.File));
            }
        }

        var key = (atlasEntry.File, atlasEntry.PathId);
        if (!atlasData.TryGetValue(key, out var data))
        {
            try { data = ReadAtlasAsset(atlasEntry, ct); }
            catch (Exception ex) when (ex is InvalidDataException or IOException or ArgumentException)
            {
                diagnostics.Add(new Diagnostic(DiagnosticSeverity.Warning,
                    $"Spine AtlasAsset '{atlasEntry.Name}' (pathId={atlasEntry.PathId}) standard layout is unreadable: {ex.Message}",
                    atlasEntry.File.DisplayPath, atlasEntry.Info.DataOffset, atlasEntry.PathId, ex));
                data = new SpineAtlasAssetData(default, []);
            }

            data ??= new SpineAtlasAssetData(default, []);
            atlasData[key] = data;
        }

        if (!data.AtlasFile.IsNull)
        {
            var textEntry = catalog.Resolve(data.AtlasFile, atlasEntry.File);
            if (textEntry is not null && textEntry.ClassId == (int)ClassId.TextAsset)
            {
                var text = TextAssetView.Read(textEntry, ct);
                return new SpineAtlas(new SpineTextSource(text.Name, textEntry.File, textEntry.PathId, 0,
                    textEntry, null, false),
                    ResolveMaterialTextures(catalog, data.Materials, atlasEntry.File));
            }
        }

        var inline = TryReadInlineText(catalog, atlasEntry, view, script, layouts, diagnostics,
            SpineInlineKind.Atlas, ct);
        if (inline is not null)
            return new SpineAtlas(inline, ResolveMaterialTextures(catalog, data.Materials, atlasEntry.File));

        diagnostics.Add(new Diagnostic(DiagnosticSeverity.Warning,
            $"Spine AtlasAsset '{atlasEntry.Name}' (pathId={atlasEntry.PathId}) has neither a TextAsset atlasFile nor an exact inline atlas field.",
            atlasEntry.File.DisplayPath, atlasEntry.Info.DataOffset, atlasEntry.PathId));
        return null;
    }

    private static SpineTextSource? TryReadInlineText(AssetCatalog catalog, AssetEntry entry,
        MonoBehaviourView view, MonoScriptInfo? script, LayoutContext layouts, DiagnosticBag diagnostics,
        SpineInlineKind kind, CancellationToken ct)
    {
        if (script is null) return null;
        var layout = TryGetLayout(entry, view, script, layouts, diagnostics, ct);
        if (layout is null) return null;

        try
        {
            using var buffer = new MemoryStream();
            view.WriteJson(buffer, layout, cancellationToken: ct);
            buffer.Position = 0;
            using var document = JsonDocument.Parse(buffer);
            var value = FindInlineText(document.RootElement, kind);
            if (value is null) return null;
            var bytes = Encoding.UTF8.GetBytes(value);
            if (kind == SpineInlineKind.Skeleton &&
                !SpineTextFormat.IsJsonSkeleton(bytes) && !SpineTextFormat.IsBinarySkeleton(bytes))
            {
                return null;
            }

            return new SpineTextSource(entry.Name, entry.File, entry.PathId, kind == SpineInlineKind.Atlas ? -1 : -2,
                null, bytes, true);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or NotSupportedException or
            ArgumentException or JsonException or TypeTreeLayoutMismatchException or TypeTreeUnsupportedLayoutException)
        {
            diagnostics.Add(new Diagnostic(DiagnosticSeverity.Warning,
                $"Spine inline {kind} text could not be read: {ex.Message}",
                entry.File.DisplayPath, entry.Info.DataOffset, entry.PathId, ex));
            return null;
        }
    }

    private static string? FindInlineText(JsonElement element, SpineInlineKind kind)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in element.EnumerateObject())
            {
                if (property.Value.ValueKind == JsonValueKind.String && IsInlineFieldName(property.Name, kind))
                {
                    var value = property.Value.GetString();
                    if (!string.IsNullOrWhiteSpace(value)) return value;
                }

                var nested = FindInlineText(property.Value, kind);
                if (nested is not null) return nested;
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray())
            {
                var nested = FindInlineText(item, kind);
                if (nested is not null) return nested;
            }
        }

        return null;
    }

    private static bool IsInlineFieldName(string name, SpineInlineKind kind)
    {
        if (kind == SpineInlineKind.Atlas)
        {
            return name.Contains("atlas", StringComparison.OrdinalIgnoreCase);
        }

        return (name.Contains("skeleton", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("skel", StringComparison.OrdinalIgnoreCase)) &&
               (name.Contains("json", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("text", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("data", StringComparison.OrdinalIgnoreCase));
    }

    private static TypeTree? TryGetLayout(AssetEntry entry, MonoBehaviourView view, MonoScriptInfo script,
        LayoutContext layouts, DiagnosticBag diagnostics, CancellationToken ct)
    {
        if (entry.HasTypeTree)
        {
            var types = entry.File.Index.Types;
            if (entry.Info.TypeId >= 0 && entry.Info.TypeId < types.Count)
                return types[entry.Info.TypeId].Type;
        }

        var resolver = layouts.GetLayouts(diagnostics, ct);
        if (resolver is null) return null;
        var resolution = resolver.ResolveLayout(script, view.Version, view.FileVersion,
            entry.File.TargetPlatform, ct);
        if (resolution.Layout is not null) return resolution.Layout;
        diagnostics.Add(new Diagnostic(DiagnosticSeverity.Warning,
            $"Spine inline fields need an exact layout: {resolution.Error}",
            entry.File.DisplayPath, entry.Info.DataOffset, entry.PathId));
        return null;
    }

    private static SpineSkeletonData? ReadSkeletonData(AssetEntry entry, CancellationToken ct)
    {
        var view = MonoBehaviourView.Read(entry, ct);
        using var source = entry.Open();
        var cursor = CreateCursor(source, view, entry, ct);
        var pptrSize = entry.File.Index.Header.Version >= 14 ? 12 : 8;
        var count = cursor.ReadCount(pptrSize);
        var atlasAssets = new PPtr[count];
        for (var i = 0; i < count; i++) atlasAssets[i] = PPtr.Read(ref cursor, entry.File.Index.Header.Version);
        cursor.ReadSingle(); // scale
        var skeletonJson = PPtr.Read(ref cursor, entry.File.Index.Header.Version);
        return new SpineSkeletonData(atlasAssets, skeletonJson);
    }

    private static SpineAtlasAssetData? ReadAtlasAsset(AssetEntry entry, CancellationToken ct)
    {
        var view = MonoBehaviourView.Read(entry, ct);
        using var source = entry.Open();
        var cursor = CreateCursor(source, view, entry, ct);
        var pptrSize = entry.File.Index.Header.Version >= 14 ? 12 : 8;
        var atlasFile = PPtr.Read(ref cursor, entry.File.Index.Header.Version);
        var count = cursor.ReadCount(pptrSize);
        var materials = new PPtr[count];
        for (var i = 0; i < count; i++) materials[i] = PPtr.Read(ref cursor, entry.File.Index.Header.Version);
        return new SpineAtlasAssetData(atlasFile, materials);
    }

    private static List<AssetEntry?> ResolveMaterialTextures(AssetCatalog catalog,
        IReadOnlyList<PPtr> materials, AssetFile owner)
    {
        if (materials.Count == 0) return [];
        var result = new List<AssetEntry?>(materials.Count);
        foreach (var pointer in materials)
        {
            if (pointer.IsNull)
            {
                result.Add(null);
                continue;
            }

            var materialEntry = catalog.Resolve(pointer, owner);
            if (materialEntry is null || materialEntry.ClassId != (int)ClassId.Material)
            {
                result.Add(null);
                continue;
            }

            try
            {
                var material = MaterialView.Read(materialEntry);
                AssetEntry? texture = null;
                foreach (var candidate in material.Info.Textures)
                {
                    if (!string.Equals(candidate.Name, "_MainTex", StringComparison.OrdinalIgnoreCase) &&
                        material.Info.Textures.Count > 1)
                    {
                        continue;
                    }

                    var resolved = catalog.Resolve(candidate.Texture, materialEntry.File);
                    if (resolved is not null && resolved.ClassId == (int)ClassId.Texture2D)
                    {
                        texture = resolved;
                        break;
                    }
                }

                result.Add(texture);
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException or ArgumentException)
            {
                result.Add(null);
            }
        }

        return result;
    }

    private static byte[] ReadBytes(SpineTextSource source, CancellationToken ct)
    {
        if (source.Bytes is not null) return source.Bytes;
        ct.ThrowIfCancellationRequested();
        return TextAssetView.Read(source.Entry!, ct).ReadAllBytes();
    }

    private static bool IsBinarySkeleton(SpineTextSource source, CancellationToken ct)
    {
        var bytes = ReadBytes(source, ct);
        return !SpineTextFormat.IsJsonSkeleton(bytes) && SpineTextFormat.IsBinarySkeleton(bytes);
    }

    private static void WriteSource(string path, SpineTextSource source, CancellationToken ct)
    {
        if (source.Bytes is not null)
        {
            File.WriteAllBytes(path, source.Bytes);
            return;
        }

        var view = TextAssetView.Read(source.Entry!, ct);
        using var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16);
        view.CopyTo(stream);
    }

    private static string SanitizePagePath(string page, int index)
    {
        var normalized = page.Replace('\\', '/');
        var directory = ExportPathPolicy.SanitizeDirectory(Path.GetDirectoryName(normalized));
        var leaf = ExportPathPolicy.SanitizeSegment(Path.GetFileName(normalized));
        if (leaf.Length == 0 || leaf == "_")
            leaf = "texture" + index.ToString(CultureInfo.InvariantCulture) + ".png";
        if (!Path.HasExtension(leaf)) leaf += ".png";
        return directory.Length == 0 ? leaf : Path.Combine(directory, leaf);
    }

    private static string SkeletonDataName(string componentName, string skeletonName)
    {
        var baseName = BaseName(componentName, isAtlas: false);
        if (baseName.Length > 0) return baseName;
        baseName = BaseName(skeletonName, isAtlas: false);
        return baseName.Length == 0 ? "spine-model" : baseName;
    }

    private static string SkeletonBaseName(string sourceName, string modelName)
    {
        var value = BaseName(sourceName, isAtlas: false);
        if (value.Length == 0) value = BaseName(modelName, isAtlas: false);
        return value.Length == 0 ? "spine" : value;
    }

    private static string AtlasBaseName(string sourceName, string modelName, int index)
    {
        var value = BaseName(sourceName, isAtlas: true);
        if (value.Length == 0) value = BaseName(modelName, isAtlas: false);
        return value.Length == 0 ? "atlas" + index.ToString(CultureInfo.InvariantCulture) : value;
    }

    private static string BaseName(string? value, bool isAtlas)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;
        var name = Path.GetFileName(value.Replace('\\', '/').Trim());
        if (name.Length == 0) return string.Empty;
        if (isAtlas)
        {
            name = TrimSuffix(name, ".atlas.txt", ".atlas", ".txt");
            name = TrimSuffix(name, "_Atlas", " Atlas", "AtlasAsset");
        }
        else
        {
            name = TrimSuffix(name, ".skel.bytes", ".skel", ".json", ".bytes", ".txt");
            name = TrimSuffix(name, "_SkeletonData", " SkeletonData", "_Skeleton", " Skeleton");
        }

        return ExportPathPolicy.SanitizeSegment(name);
    }

    private static string TrimSuffix(string value, params string[] suffixes)
    {
        foreach (var suffix in suffixes)
        {
            if (value.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                return value[..^suffix.Length];
        }

        return value;
    }

    private static bool IsSkeletonDataAsset(MonoScriptInfo script)
        => EndsWithName(script.FullName, "SkeletonDataAsset");

    private static bool EndsWithName(string value, string suffix)
        => value.EndsWith(suffix, StringComparison.Ordinal);

    private static SourceCursor CreateCursor(IRandomAccessSource source, MonoBehaviourView view,
        AssetEntry entry, CancellationToken ct)
    {
        var order = entry.File.Index.Header.Endianess == 0 ? ByteOrder.LittleEndian : ByteOrder.BigEndian;
        return new SourceCursor(source, view.PayloadOffset, source.Length - view.PayloadOffset, order,
            bufferSize: (int)Math.Min(1 << 16, source.Length), cancellationToken: ct);
    }

    private sealed class LayoutContext : IDisposable
    {
        private readonly string? _configuredDirectory;
        private readonly Lock _gate = new();
        private readonly Dictionary<string, ManagedAssemblyCatalog?> _assemblies =
            new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<ManagedAssemblyCatalog, ManagedLayoutResolver> _resolvers = [];

        public LayoutContext(string? configuredDirectory, DiagnosticBag diagnostics)
        {
            _configuredDirectory = configuredDirectory;
            _ = diagnostics;
        }

        public ManagedAssemblyCatalog? GetAssemblies(DiagnosticBag diagnostics, CancellationToken ct)
        {
            lock (_gate)
            {
                var directory = ManagedAssemblyDirectory.ResolveSelected(_configuredDirectory);
                if (directory is null) return null;
                if (_assemblies.TryGetValue(directory, out var existing)) return existing;
                var catalog = ManagedAssemblyCatalog.TryOpen(directory, diagnostics, ct);
                _assemblies.Add(directory, catalog);
                return catalog;
            }
        }

        public ManagedLayoutResolver? GetLayouts(DiagnosticBag diagnostics, CancellationToken ct)
        {
            var catalog = GetAssemblies(diagnostics, ct);
            if (catalog is null) return null;
            lock (_gate)
            {
                if (!_resolvers.TryGetValue(catalog, out var resolver))
                {
                    _resolvers.Add(catalog, resolver = new ManagedLayoutResolver(catalog));
                }
                return resolver;
            }
        }

        public void Dispose()
        {
            foreach (var catalog in _assemblies.Values) catalog?.Dispose();
            _assemblies.Clear();
            _resolvers.Clear();
        }
    }

    private sealed class TextureIndex
    {
        private readonly Dictionary<string, List<AssetEntry>> _byName;

        private TextureIndex(Dictionary<string, List<AssetEntry>> byName) => _byName = byName;

        public static TextureIndex Build(AssetCatalog catalog, CancellationToken ct)
        {
            var byName = new Dictionary<string, List<AssetEntry>>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in catalog.OfClass((int)ClassId.Texture2D))
            {
                ct.ThrowIfCancellationRequested();
                Add(byName, entry.Name, entry);
                var leaf = Path.GetFileName(entry.Name.Replace('\\', '/'));
                Add(byName, leaf, entry);
                Add(byName, Path.GetFileNameWithoutExtension(leaf), entry);
            }

            return new TextureIndex(byName);
        }

        public AssetEntry? Find(string page, AssetFile owner, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            var leaf = Path.GetFileName(page.Replace('\\', '/'));
            var candidates = new List<AssetEntry>();
            foreach (var key in new[] { leaf, Path.GetFileNameWithoutExtension(leaf), page })
            {
                if (string.IsNullOrWhiteSpace(key) || !_byName.TryGetValue(key, out var values)) continue;
                foreach (var value in values)
                {
                    if (!candidates.Contains(value)) candidates.Add(value);
                }
            }

            if (candidates.Count == 0) return null;
            foreach (var candidate in candidates)
            {
                if (ReferenceEquals(candidate.File, owner)) return candidate;
            }

            var container = owner.ContainerPath;
            if (!string.IsNullOrEmpty(container))
            {
                foreach (var candidate in candidates)
                {
                    if (string.Equals(candidate.File.ContainerPath, container, StringComparison.OrdinalIgnoreCase))
                        return candidate;
                }
            }

            return candidates[0];
        }

        private static void Add(Dictionary<string, List<AssetEntry>> byName, string? key, AssetEntry entry)
        {
            if (string.IsNullOrWhiteSpace(key)) return;
            if (!byName.TryGetValue(key, out var values)) byName.Add(key, values = []);
            if (!values.Contains(entry)) values.Add(entry);
        }
    }

    private enum SpineInlineKind
    {
        Atlas,
        Skeleton,
    }

    private sealed record SpineGraph(IReadOnlyList<SpineModel> Models, IReadOnlyList<string> Warnings);

    private sealed record SpineModel(string Name, SpineTextSource Skeleton, bool Binary,
        IReadOnlyList<SpineAtlas> Atlases, int PageCount);

    private sealed record SpineAtlas(SpineTextSource Text, IReadOnlyList<AssetEntry?> PreferredTextures)
    {
        private byte[]? _bytes;
        // Atlas bytes are needed by scan (page counts) and export (pages, page names); read once.
        public byte[] Bytes(CancellationToken ct) => _bytes ??= ReadBytes(Text, ct);
    }

    private sealed record SpineTextSource(string Name, AssetFile File, long PathId, int Offset,
        AssetEntry? Entry, byte[]? Bytes, bool Inline)
    {
        public SpineSourceKey Key => new(File, PathId, Offset);
        /// <summary>Serialized object offset for diagnostics; inline blobs have no entry.</summary>
        public long DataOffset => Entry?.Info.DataOffset ?? -1;
    }

    private readonly record struct SpineSourceKey(AssetFile File, long PathId, int Offset);

    private sealed record SpineSkeletonData(IReadOnlyList<PPtr> AtlasAssets, PPtr SkeletonJson);

    private sealed record SpineAtlasAssetData(PPtr AtlasFile, IReadOnlyList<PPtr> Materials);

    private sealed record SpineSkeletonDataLink(AssetEntry Entry, MonoBehaviourView View, MonoScriptInfo Script,
        SpineSkeletonData Data);
}
