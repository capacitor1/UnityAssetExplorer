using UnityAssetExplorer.Core.Export;
using UnityAssetExplorer.Core.Games;
using UnityAssetExplorer.Core.IO.Cache;
using UnityAssetExplorer.Core.Session;

namespace UnityAssetExplorer.Map;

internal sealed record MapExportOptions(
    string OutputDirectory,
    bool IncludeDependencies,
    ExportMode Mode,
    ExportLayout Layout,
    int MaxDegreeOfParallelism,
    byte[]? UnityCnKey = null);

internal static class MapExporter
{
    public static ExportSummary Export(MapReader reader, IReadOnlyList<MapObjectRow> selected,
        MapExportOptions options, IProgress<AssetExportProgress>? progress, CancellationToken cancellationToken)
    {
        if (selected.Count == 0) throw new InvalidOperationException("No objects are selected.");
        var ids = options.IncludeDependencies
            ? reader.GetDependencyClosure(selected.Select(static row => row.Id).ToHashSet())
            : selected.Select(static row => row.Id).ToHashSet();
        var rows = reader.GetRowsByIds(ids);
        if (rows.Count == 0) throw new InvalidOperationException("The selected map rows no longer exist.");

        var ranges = new List<AssetSourceRange>();
        var rangeKeys = new HashSet<(string Path, long Offset, long Length)>();
        var missing = new List<string>();
        foreach (var group in rows.GroupBy(static row => (row.SourcePath, row.SourceOffset, row.SourceLength)))
        {
            var path = ResolveSource(reader, group.Key.SourcePath);
            if (path is null)
            {
                missing.Add(group.Key.SourcePath);
                continue;
            }
            if (rangeKeys.Add((path, group.Key.SourceOffset, group.Key.SourceLength)))
                ranges.Add(new(path, group.Key.SourceOffset, group.Key.SourceLength));
        }
        if (missing.Count != 0)
            throw new FileNotFoundException(
                $"{missing.Count} map source file(s) are missing or were moved. Use Locate Sources first. First missing: {missing[0]}");

        using var ooz = NativeSupport.CreateOoz();
        using var acl = NativeSupport.CreateAcl(new CacheOptions());
        using var fbx = NativeSupport.CreateFbx();
        using var disassembler = NativeSupport.CreateDisassembler();
        var unityCnKey = ReadOnlySpan<byte>.Empty;
        if (GamePluginRegistry.RequiresUnityCnKey(reader.Info.PluginId))
        {
            if (options.UnityCnKey is not { Length: 16 } key)
                throw new InvalidOperationException(
                    "This map uses Unity (CN); select a 16-byte UnityCN key before exporting.");
            unityCnKey = key;
        }
        var plugin = GamePluginRegistry.Resolve(reader.Info.PluginId, ooz, unityCnKey);
        using var session = AssetSession.Create(plugin: plugin);
        session.LoadRanges(ranges, options.MaxDegreeOfParallelism, cancellationToken: cancellationToken);
        var catalog = session.BuildCatalog(options.MaxDegreeOfParallelism, cancellationToken: cancellationToken);

        var lookup = new Dictionary<string, AssetEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in catalog.Files)
        {
            var locator = file.Locator;
            if (locator is null) continue;
            var key = Key(locator.SourcePath, locator.SourceOffset, locator.SourceLength,
                file.ContainerPath ?? string.Empty);
            foreach (var entry in catalog.GetEntries(file))
                lookup[key + "|" + entry.PathId] = entry;
        }

        var entries = new List<AssetEntry>(rows.Count);
        var unresolved = new List<string>();
        foreach (var row in rows.OrderBy(static row => row.Id))
        {
            var path = ResolveSource(reader, row.SourcePath);
            if (path is null) continue;
            var key = Key(path, row.SourceOffset, row.SourceLength, row.NodePath ?? string.Empty) + "|" + row.PathId;
            if (lookup.TryGetValue(key, out var entry)) entries.Add(entry);
            else unresolved.Add($"{row.SourcePath} :: {row.PathId} ({row.TypeName})");
        }
        if (unresolved.Count != 0)
            throw new InvalidDataException(
                $"{unresolved.Count} selected object(s) were not found in the selectively opened source ranges. First: {unresolved[0]}");

        var exportOptions = new ExportOptions
        {
            OutputDirectory = options.OutputDirectory,
            Mode = options.Mode,
            Layout = options.Layout,
            MaxDegreeOfParallelism = options.MaxDegreeOfParallelism,
            Cache = new CacheOptions(),
            AclDecoder = acl,
            FbxExporter = fbx,
        };
        var registry = BuiltInExporters.CreateRegistry(disassembler);
        var runner = new AssetExportSession(catalog, exportOptions, registry, session.Diagnostics);
        return runner.Run(entries, progress, cancellationToken);
    }

    private static string? ResolveSource(MapReader reader, string relativePath)
    {
        if (string.IsNullOrWhiteSpace(reader.RootPath)) return null;
        var candidate = Path.Combine(reader.RootPath, relativePath.Replace('/', Path.DirectorySeparatorChar));
        return File.Exists(candidate) ? Path.GetFullPath(candidate) : null;
    }

    private static string Key(string path, long offset, long length, string nodePath)
        => Path.GetFullPath(path).ToUpperInvariant() + "|" + offset + "|" + length + "|" + nodePath;
}
