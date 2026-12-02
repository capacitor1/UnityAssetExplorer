using UnityAssetExplorer.Core.Diagnostics;
using UnityAssetExplorer.Core.Formats.Container;
using UnityAssetExplorer.Core.Formats.Detection;
using UnityAssetExplorer.Core.Formats.SerializedFile;
using UnityAssetExplorer.Core.Games;
using UnityAssetExplorer.Core.IO;
using UnityAssetExplorer.Core.Session;

namespace UnityAssetExplorer.Map;

internal static class MapBuilder
{
    private const int BatchSize = 16;
    private const int ObjectChunkSize = 256;
    private const int IndexJobGroupSize = 4;

    public static void Build(MapBuildOptions options, IProgress<MapBuildProgress>? progress,
        CancellationToken cancellationToken)
    {
        var root = Path.GetFullPath(options.RootPath);
        if (!Directory.Exists(root)) throw new DirectoryNotFoundException(root);
        var output = Path.GetFullPath(options.OutputPath);
        Directory.CreateDirectory(Path.GetDirectoryName(output)!);

        var baseMapPath = string.IsNullOrWhiteSpace(options.BaseMapPath)
            ? null
            : Path.GetFullPath(options.BaseMapPath);
        if (baseMapPath is not null && string.Equals(output, baseMapPath, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Incremental build output must differ from the base map.");
        var pluginId = options.PluginId;
        var pluginName = options.PluginDisplayName;
        IReadOnlyList<MapSourceRow> baseSources = [];
        if (baseMapPath is not null)
        {
            if (!File.Exists(baseMapPath))
                throw new FileNotFoundException(MapI18n.T("map.error.baseMapMissing"), baseMapPath);
            using var baseReader = new MapReader(baseMapPath);
            pluginId = baseReader.Info.PluginId;
            pluginName = baseReader.Info.PluginName;
            baseSources = baseReader.Sources;
        }

        using var ooz = NativeSupport.CreateOoz();
        var unityCnKey = ReadOnlySpan<byte>.Empty;
        if (GamePluginRegistry.RequiresUnityCnKey(pluginId))
        {
            if (options.UnityCnKey is not { Length: 16 } key)
                throw new InvalidOperationException(MapI18n.T("map.error.keyRequired16"));
            unityCnKey = key;
        }
        var plugin = GamePluginRegistry.Resolve(pluginId, ooz, unityCnKey);

        progress?.Report(new(MapI18n.T("map.progress.scanning"), 0, 1));
        var currentSources = EnumerateCurrentSources(root);
        var copiedSourceIds = new List<long>();
        List<CurrentSourceFile> probeSources;
        if (baseMapPath is null)
        {
            probeSources = currentSources;
        }
        else
        {
            probeSources = SelectIncrementalSources(currentSources, baseSources, copiedSourceIds);
        }

        var candidateSources = ProbeSources(probeSources, plugin, out var concatenated);
        var candidateArray = new string[candidateSources.Count];
        for (var i = 0; i < candidateArray.Length; i++) candidateArray[i] = candidateSources[i].Path;
        var totalSources = copiedSourceIds.Count + candidateSources.Count;

        var temporary = output + ".building-" + Guid.NewGuid().ToString("N");
        var completed = false;
        var hasErrors = false;
        try
        {
            using var writer = new MapBuildWriter(temporary, pluginId, pluginName, root);
            var sourceIds = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            var preparedSources = PrepareSources(candidateSources, progress, cancellationToken);
            if (copiedSourceIds.Count > 0)
            {
                progress?.Report(new(MapI18n.T("map.progress.copying"), 0, totalSources));
                writer.CopyUnchangedSources(baseMapPath!, copiedSourceIds, cancellationToken);
                progress?.Report(new(MapI18n.T("map.progress.copying"), copiedSourceIds.Count, totalSources));
            }

            for (var i = 0; i < preparedSources.Length; i++)
            {
                var prepared = preparedSources[i];
                cancellationToken.ThrowIfCancellationRequested();
                var sourceId = writer.InsertSource(prepared.RelativePath, prepared.Size, prepared.ModifiedUtcTicks,
                    prepared.Hash, prepared.Status, prepared.Error);
                sourceIds[prepared.Path] = sourceId;
                if (prepared.Error is not null)
                    writer.InsertError(sourceId, null, null, null, "source", 2, prepared.Error, prepared.ExceptionType);
                if (prepared.Status == MapSourceStatus.Failed) hasErrors = true;
            }
            progress?.Report(new(MapI18n.T("map.progress.writingSources"), totalSources, totalSources));

            var parallelism = Math.Max(1, Environment.ProcessorCount);
            var processed = copiedSourceIds.Count;
            foreach (var batch in BuildBatches(candidateArray, concatenated))
            {
                cancellationToken.ThrowIfCancellationRequested();
                using var session = AssetSession.Create(plugin: plugin);
                AssetCatalog catalog;
                try
                {
                    catalog = session.LoadFiles(batch, Math.Min(parallelism, 8), cancellationToken: cancellationToken);
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or
                    ArgumentException or NotSupportedException or OverflowException)
                {
                    hasErrors = true;
                    foreach (var path in batch)
                    {
                        if (!sourceIds.TryGetValue(path, out var sourceId)) continue;
                        writer.UpdateSourceStatus(sourceId, MapSourceStatus.Failed, ex.Message);
                        writer.InsertError(sourceId, null, null, null, "load", 2, ex.Message, ex.GetType().Name);
                    }
                    progress?.Report(new(MapI18n.T("map.progress.indexing"), Math.Min(totalSources, processed + batch.Length),
                        totalSources, Path.GetFileName(batch[^1])));
                    processed += batch.Length;
                    continue;
                }

                var filesBySource = catalog.Files
                    .GroupBy(file => file.SourcePath, StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(group => group.Key, group => group.ToArray(), StringComparer.OrdinalIgnoreCase);
                var jobs = new List<FileJob>();
                foreach (var path in batch)
                {
                    if (!sourceIds.TryGetValue(path, out var sourceId)) continue;
                    filesBySource.TryGetValue(path, out var files);
                    if (files is null || files.Length == 0)
                    {
                        writer.UpdateSourceStatus(sourceId, MapSourceStatus.Empty, null);
                        continue;
                    }
                    writer.UpdateSourceStatus(sourceId, MapSourceStatus.Indexed, null);
                    var sourceSize = new FileInfo(path).Length;
                    foreach (var file in files)
                    {
                        var locator = file.Locator ?? new AssetLocator(file.SourcePath, 0, sourceSize,
                            file.ContainerPath, 0, 0);
                        var kind = locator.SourceOffset == 0 && locator.SourceLength == sourceSize
                            ? "file" : "container";
                        var unitId = writer.GetOrCreateUnit(sourceId, locator.SourceOffset,
                            locator.SourceLength, kind);
                        var fileId = writer.InsertFile(unitId, locator.ContainerPath ?? file.ContainerPath ?? string.Empty,
                            locator.NodeOffset, locator.NodeSize, file.UnityVersion, file.TargetPlatform,
                            file.Index.EnableTypeTree);
                        for (var externalIndex = 0; externalIndex < file.Index.Externals.Count; externalIndex++)
                            writer.InsertExternal(fileId, externalIndex + 1, file.Index.Externals[externalIndex].FileName);
                        jobs.Add(new FileJob(sourceId, unitId, fileId, catalog.GetEntries(file)));
                    }
                }

                for (var jobStart = 0; jobStart < jobs.Count; jobStart += IndexJobGroupSize)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var groupCount = Math.Min(IndexJobGroupSize, jobs.Count - jobStart);
                    var innerDegree = Math.Max(1, parallelism / groupCount);
                    Parallel.For(0, groupCount, new ParallelOptions
                    {
                        MaxDegreeOfParallelism = groupCount,
                        CancellationToken = cancellationToken,
                    }, jobOffset =>
                    {
                        var job = jobs[jobStart + jobOffset];
                        job.Prepared = PrepareFileObjects(job.Entries, innerDegree, cancellationToken);
                    });

                    for (var jobOffset = 0; jobOffset < groupCount; jobOffset++)
                    {
                        var job = jobs[jobStart + jobOffset];
                        for (var index = 0; index < job.Entries.Count; index++)
                        {
                            var entry = job.Entries[index];
                            var item = job.Prepared![index];
                            var container = catalog.GetContainerPath(entry);
                            var objectId = writer.InsertObject(job.FileId, entry.PathId, entry.ClassId, entry.TypeName,
                                item.Name, container, entry.Info.DataOffset, entry.Size, item.Hash);
                            if (item.NameError is not null)
                            {
                                hasErrors = true;
                                writer.InsertError(job.SourceId, job.UnitId, job.FileId, objectId, "name", 2,
                                    item.NameError.Message, item.NameError.GetType().Name);
                            }
                            if (item.HashError is not null)
                            {
                                hasErrors = true;
                                writer.InsertError(job.SourceId, job.UnitId, job.FileId, objectId, "hash", 2,
                                    item.HashError.Message, item.HashError.GetType().Name);
                            }
                            if (item.ReferenceError is not null)
                                writer.InsertError(job.SourceId, job.UnitId, job.FileId, objectId, "references", 1,
                                    item.ReferenceError.Message, item.ReferenceError.GetType().Name);
                            for (var referenceIndex = 0; referenceIndex < item.References.Count; referenceIndex++)
                            {
                                var reference = item.References[referenceIndex];
                                writer.InsertReference(objectId, reference.Relation, referenceIndex,
                                    reference.Target.FileId, reference.Target.PathId);
                            }
                        }
                        job.Prepared = null;
                    }
                }

                foreach (var diagnostic in session.Diagnostics.Snapshot())
                {
                    var sourceId = MatchSource(diagnostic.File, sourceIds);
                    writer.InsertError(sourceId, null, null, null, "load", (int)diagnostic.Severity,
                        diagnostic.DetailText, diagnostic.Exception?.GetType().Name, diagnostic.Offset);
                    if (diagnostic.Severity == DiagnosticSeverity.Error)
                    {
                        hasErrors = true;
                        if (sourceId is { } id) writer.UpdateSourceStatus(id, MapSourceStatus.Failed, diagnostic.Message);
                    }
                }

                progress?.Report(new(MapI18n.T("map.progress.indexing"), Math.Min(totalSources, processed + batch.Length),
                    totalSources, Path.GetFileName(batch[^1])));
                processed += batch.Length;
            }

            progress?.Report(new(MapI18n.T("map.progress.resolving"), totalSources, totalSources));
            writer.ResolveExternals();
            writer.ResolveReferences();
            writer.FinalizeMap(!hasErrors);
            completed = true;
        }
        finally
        {
            if (completed)
            {
                File.Move(temporary, output, overwrite: true);
            }
            else
            {
                TryDelete(temporary);
                TryDelete(temporary + "-wal");
                TryDelete(temporary + "-shm");
            }
        }
    }

    private static List<CurrentSourceFile> EnumerateCurrentSources(string root)
    {
        var sources = new List<CurrentSourceFile>();
        foreach (var path in Directory.EnumerateFiles(root, "*", new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = false,
            AttributesToSkip = 0,
            ReturnSpecialDirectories = false,
        }))
        {
            try
            {
                var info = new FileInfo(path);
                sources.Add(new CurrentSourceFile(path,
                    Path.GetRelativePath(root, path).Replace('\\', '/'),
                    info.Length, info.LastWriteTimeUtc.Ticks));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                // A file removed between enumeration and stat is outside the snapshot; the next build sees it.
            }
        }
        sources.Sort(static (left, right) => StringComparer.OrdinalIgnoreCase.Compare(left.Path, right.Path));
        return sources;
    }

    /// <summary>
    /// Partitions the current tree into sources that can be copied verbatim from the base map
    /// (same path, size and UTC mtime) and sources that must be probed and indexed again.
    /// Failed or empty base sources are always retried because previous failures may be transient.
    /// </summary>
    private static List<CurrentSourceFile> SelectIncrementalSources(List<CurrentSourceFile> current,
        IReadOnlyList<MapSourceRow> baseSources, List<long> copiedSourceIds)
    {
        var currentByPath = new Dictionary<string, CurrentSourceFile>(StringComparer.OrdinalIgnoreCase);
        foreach (var source in current)
            currentByPath.TryAdd(source.RelativePath, source);

        var basePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var probe = new List<CurrentSourceFile>();
        foreach (var old in baseSources)
        {
            basePaths.Add(old.RelativePath);
            if (!currentByPath.TryGetValue(old.RelativePath, out var source)) continue;
            var canCopy = old.Status == MapSourceStatus.Indexed;
            if (canCopy && source.Size == old.Size && source.MTimeUtcTicks == old.MTimeUtcTicks)
                copiedSourceIds.Add(old.Id);
            else
                probe.Add(source);
        }
        foreach (var source in current)
            if (!basePaths.Contains(source.RelativePath)) probe.Add(source);
        return probe;
    }

    private static List<CurrentSourceFile> ProbeSources(IReadOnlyList<CurrentSourceFile> sources,
        GamePlugin plugin, out HashSet<string> concatenated)
    {
        concatenated = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var ordered = new CurrentSourceFile[sources.Count];
        for (var i = 0; i < ordered.Length; i++) ordered[i] = sources[i];
        Array.Sort(ordered, static (left, right) =>
            StringComparer.OrdinalIgnoreCase.Compare(left.Path, right.Path));

        var candidates = new List<CurrentSourceFile>(ordered.Length);
        foreach (var source in ordered)
        {
            if (!ProbeSource(source.Path, plugin, out var isConcatenated)) continue;
            candidates.Add(source);
            if (isConcatenated) concatenated.Add(source.Path);
        }
        return candidates;
    }

    private static PreparedSource[] PrepareSources(IReadOnlyList<CurrentSourceFile> candidates,
        IProgress<MapBuildProgress>? progress, CancellationToken cancellationToken)
    {
        var prepared = new PreparedSource[candidates.Count];
        var hashed = 0;
        Parallel.For(0, candidates.Count, new ParallelOptions
        {
            MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount),
            CancellationToken = cancellationToken,
        }, i =>
        {
            var source = candidates[i];
            byte[] hash;
            string? error = null;
            string? exceptionType = null;
            var status = MapSourceStatus.Indexed;
            try
            {
                hash = MapHash.HashFile(source.Path, cancellationToken);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                hash = new byte[32];
                error = ex.Message;
                exceptionType = ex.GetType().Name;
                status = MapSourceStatus.Failed;
            }
            prepared[i] = new PreparedSource(source.Path, source.RelativePath, source.Size,
                source.MTimeUtcTicks, hash, status, error, exceptionType);
            var done = Interlocked.Increment(ref hashed);
            if ((done & 63) == 0 || done == candidates.Count)
                progress?.Report(new(MapI18n.T("map.progress.hashing"), done, candidates.Count, Path.GetFileName(source.Path)));
        });
        return prepared;
    }

    private static PreparedObject[] PrepareFileObjects(IReadOnlyList<AssetEntry> entries, int parallelism,
        CancellationToken cancellationToken)
    {
        var prepared = new PreparedObject[entries.Count];
        for (var start = 0; start < entries.Count; start += ObjectChunkSize)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var count = Math.Min(ObjectChunkSize, entries.Count - start);
            var chunk = PrepareObjects(entries, start, count, parallelism, cancellationToken);
            Array.Copy(chunk, 0, prepared, start, count);
        }
        return prepared;
    }

    private static PreparedObject[] PrepareObjects(IReadOnlyList<AssetEntry> entries, int start, int count,
        int parallelism, CancellationToken cancellationToken)
    {        var prepared = new PreparedObject[count];
        Parallel.For(0, count, new ParallelOptions
        {
            MaxDegreeOfParallelism = parallelism,
            CancellationToken = cancellationToken,
        }, index =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var entry = entries[start + index];
            string name;
            Exception? nameError = null;
            try
            {
                name = entry.GetName(cancellationToken);
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException or ArgumentException or
                OverflowException or EndOfStreamException)
            {
                name = string.Empty;
                nameError = ex;
            }

            byte[] hash;
            Exception? hashError = null;
            try
            {
                using var objectSource = entry.Open();
                hash = MapHash.HashSource(objectSource, cancellationToken);
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException or ArgumentException or
                OverflowException or EndOfStreamException)
            {
                hash = new byte[32];
                hashError = ex;
            }

            var references = new List<MapPptrReference>();
            Exception? referenceError = null;
            try
            {
                MapReferenceCollector.Collect(entry, references, cancellationToken);
            }
            catch (Exception ex) when (ex is InvalidDataException or NotSupportedException or
                ArgumentException or IOException or OverflowException or EndOfStreamException)
            {
                referenceError = ex;
            }
            prepared[index] = new PreparedObject(name, hash, references, nameError, hashError, referenceError);
        });
        return prepared;
    }

    private static List<string[]> BuildBatches(string[] candidates, HashSet<string> concatenated)
    {
        var batches = new List<string[]>();
        var normal = new List<string>(BatchSize);
        foreach (var path in candidates)
        {
            if (concatenated.Contains(path))
            {
                if (normal.Count > 0)
                {
                    batches.Add([.. normal]);
                    normal.Clear();
                }
                batches.Add([path]);
                continue;
            }
            normal.Add(path);
            if (normal.Count == BatchSize)
            {
                batches.Add([.. normal]);
                normal.Clear();
            }
        }
        if (normal.Count > 0) batches.Add([.. normal]);
        return batches;
    }

    private static bool ProbeSource(string path, GamePlugin plugin, out bool concatenated)
    {
        concatenated = false;
        try
        {
            var info = new FileInfo(path);
            if (info.Length == 0) return false;
            using var source = FileSource.Open(path);
            var kind = FileProbe.Detect(source);
            IContainerHandler? selected = null;
            foreach (var handler in plugin.Containers)
            {
                if (handler.CanOpen(source))
                {
                    selected = handler;
                    break;
                }
            }
            if (selected is IConcatenatedContainerHandler chain &&
                chain.TryGetUnitLength(source, out var unitLength) &&
                unitLength > 0 && unitLength < source.Length)
            {
                concatenated = true;
            }
            return selected is not null ||
                kind is FileKind.SerializedFile or FileKind.UnityFsBundle;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or
            NotSupportedException or InvalidDataException or OverflowException)
        {
            return false;
        }
    }

    private static long? MatchSource(string? diagnosticFile, Dictionary<string, long> sourceIds)
    {
        if (string.IsNullOrWhiteSpace(diagnosticFile)) return null;
        var path = diagnosticFile;
        var arrow = path.IndexOf(" -> ", StringComparison.Ordinal);
        if (arrow >= 0) path = path[..arrow];
        if (sourceIds.TryGetValue(path, out var id)) return id;
        try
        {
            var full = Path.GetFullPath(path);
            return sourceIds.TryGetValue(full, out id) ? id : null;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private readonly record struct CurrentSourceFile(
        string Path, string RelativePath, long Size, long MTimeUtcTicks);

    private sealed record PreparedSource(string Path, string RelativePath, long Size, long ModifiedUtcTicks,
        byte[] Hash, int Status, string? Error, string? ExceptionType);

    private sealed record PreparedObject(string Name, byte[] Hash, List<MapPptrReference> References,
        Exception? NameError, Exception? HashError, Exception? ReferenceError);

    private sealed class FileJob(long sourceId, long unitId, long fileId, IReadOnlyList<AssetEntry> entries)
    {
        public long SourceId { get; } = sourceId;
        public long UnitId { get; } = unitId;
        public long FileId { get; } = fileId;
        public IReadOnlyList<AssetEntry> Entries { get; } = entries;
        public PreparedObject[]? Prepared { get; set; }
    }
}
