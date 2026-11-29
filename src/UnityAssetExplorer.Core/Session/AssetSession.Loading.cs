using System.Collections.Concurrent;
using UnityAssetExplorer.Core.Diagnostics;
using UnityAssetExplorer.Core.Formats.Container;
using UnityAssetExplorer.Core.Formats.Container.Bundle;
using UnityAssetExplorer.Core.Formats.Detection;
using UnityAssetExplorer.Core.Formats.SerializedFile;
using UnityAssetExplorer.Core.IO;
using UnityAssetExplorer.Core.IO.Buffers;
using UnityAssetExplorer.Core.IO.Cache;

namespace UnityAssetExplorer.Core.Session;

public sealed partial class AssetSession
{
    private PendingFiles PrepareFiles(IReadOnlyList<string> paths, int degree, IProgress<AssetLoadProgress>? progress,
        bool throwRootOpenFailure, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var inputs = new string?[paths.Count];
        var inputFailures = new Exception?[paths.Count];
        for (var i = 0; i < inputs.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                ArgumentException.ThrowIfNullOrWhiteSpace(paths[i]);
                var fullPath = Path.GetFullPath(paths[i]);
                inputs[i] = fullPath;
            }
            catch (Exception ex) when (!throwRootOpenFailure && IsInputFailure(ex))
            {
                // Keep an unusable path attached to its own root so the remaining requested
                // files still open instead of aborting the whole batch.
                inputFailures[i] = ex;
            }
        }
        var roots = new InputLoad?[inputs.Length];
        var chainDegree = Math.Max(1, degree / Math.Max(1, inputs.Length));
        var phase = _progressReporter.Begin(progress, AssetLoadStage.Opening, inputs.Length, "session.root-files");
        var availableLanes = new ConcurrentQueue<CacheWriteLane>();
        var laneCount = throwRootOpenFailure ? 0 : Math.Min(Math.Min(degree, inputs.Length), Cache.Options.WriteLaneCount);
        for (var i = 0; i < laneCount; i++) availableLanes.Enqueue(Cache.CreateWriteLane(i));
        var sharedLaneOrdinal = -1;
        try
        {
            void OpenInput(int ordinal)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var rootPath = inputs[ordinal] ?? paths[ordinal] ?? string.Empty;
                var root = new InputLoad(rootPath,
                    name => _inputPathsByName.TryGetValue(name, out var path) ? path : null);
                roots[ordinal] = root;
                phase.Start(root.RootPath);
                CacheWriteLane? lane = null;
                var exclusive = false;
                if (!throwRootOpenFailure)
                {
                    exclusive = availableLanes.TryDequeue(out lane);
                    lane ??= Cache.CreateWriteLane((int)((uint)Interlocked.Increment(ref sharedLaneOrdinal) %
                        (uint)Cache.Options.WriteLaneCount));
                }
                try
                {
                    // Pin the entire root's concatenated/nested expansion. Selecting lane zero
                    // separately for every growing writer creates thousands of one-entry blocks
                    // when otherwise independent root workers interleave.
                    using var scope = lane is null ? null : Cache.EnterWriteLane(lane);
                    try
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        if (inputFailures[ordinal] is { } failure)
                        {
                            root.Diagnostics.Add(new(DiagnosticSeverity.Error,
                                $"Opening root file failed: {failure.Message}", root.RootPath, Exception: failure));
                        }
                        else
                        {
                            var source = FileSource.Open(root.RootPath);
                            root.Own(source);
                            // Register only after a successful open. Failed/cancelled roots must not
                            // poison the session-wide external-name fallback.
                            var fileName = Path.GetFileName(root.RootPath);
                            if (fileName.Length != 0) _inputPathsByName.TryAdd(fileName, root.RootPath);
                            ExpandInput(root, source, chainDegree, cancellationToken);
                        }
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex) when (!throwRootOpenFailure && IsInputFailure(ex))
                    {
                        root.Diagnostics.Add(new(DiagnosticSeverity.Error, $"Opening root file failed: {ex.Message}", root.RootPath, Exception: ex));
                    }
                    phase.Complete(root.RootPath);
                }
                finally
                {
                    if (exclusive) availableLanes.Enqueue(lane!);
                }
            }

            if (inputs.Length == 1 && throwRootOpenFailure)
                OpenInput(0); // Keep the legacy root IOException type, without a TPL aggregate wrapper.
            else
                Parallel.For(0, inputs.Length, new ParallelOptions
                {
                    MaxDegreeOfParallelism = degree,
                    CancellationToken = cancellationToken,
                }, OpenInput);

            var existing = Volatile.Read(ref _files).Items;
            long count = existing.Length;
            foreach (var root in roots)
            {
                cancellationToken.ThrowIfCancellationRequested();
                count = checked(count + (root?.Files.Count ?? 0));
            }
            var files = new AssetFile[ArrayCapacity.Length(count)];
            existing.CopyTo(files, 0);
            var offset = existing.Length;
            foreach (var root in roots)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (root is null) continue;
                root.Files.CopyTo(files, offset);
                offset += root.Files.Count;
            }
            cancellationToken.ThrowIfCancellationRequested();
            phase.Finish();
            if (phase.ObserverFailure is { } observerFailure)
            {
                _diagnostics.Error("The load-progress observer failed; loading continued.",
                    exception: observerFailure);
            }
            return new PendingFiles(roots, new FileSnapshot(files));
        }
        catch
        {
            foreach (var root in roots) root?.Dispose();
            throw;
        }
    }

    private void ExpandInput(InputLoad root, FileSource source, int chainDegree,
        CancellationToken cancellationToken)
    {
        if (chainDegree > 1 && TryGetChainUnits(source, cancellationToken, out var units))
        {
            ExpandConcatenated(root, source, units, chainDegree, cancellationToken);
            return;
        }
        ExpandStack(root, new OpenWork(source, root.RootPath, null, null, null,
            SourceOffset: 0, SourceLength: source.Length, NodeOffset: 0, NodeSize: source.Length),
            cancellationToken);
    }

    /// <summary>
    /// A concatenated container (for example many small VFS units in one file) is split into
    /// independent units and expanded with bounded parallelism. The unit boundaries are measured
    /// with a read-ahead window; files/diagnostics are merged in unit order, so the result is the
    /// same as the sequential walk. A single-unit source returns false and keeps the old path.
    /// </summary>
    private bool TryGetChainUnits(FileSource source, CancellationToken cancellationToken,
        out List<(long Offset, long Length)> units)
    {
        units = [];
        IConcatenatedContainerHandler? chain = null;
        foreach (var handler in Plugin.Containers)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!handler.CanOpen(source)) continue;
            chain = handler as IConcatenatedContainerHandler;
            break;
        }
        if (chain is null) return false;
        if (!chain.TryGetUnitLength(source, out var first) || first <= 0 || first >= source.Length)
            return false;

        using var window = new SequentialWindowSource(source, 1 << 20);
        long offset = 0;
        while (offset < source.Length)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var remaining = source.Length - offset;
            using var slice = window.Slice(offset, remaining);
            if (!chain.CanOpen(slice) || !chain.TryGetUnitLength(slice, out var length) ||
                length <= 0 || length > remaining)
            {
                // Keep the remainder as one unit so the normal per-work error isolation reports it.
                units.Add((offset, remaining));
                break;
            }
            units.Add((offset, length));
            offset += length;
        }
        return units.Count > 1;
    }

    private void ExpandConcatenated(InputLoad root, FileSource source,
        List<(long Offset, long Length)> units, int degree, CancellationToken cancellationToken)
    {
        // Contiguous batches preserve unit order when merged; more batches than workers keep
        // uneven units from leaving one batch as the tail.
        var batchCount = Math.Min(units.Count, Math.Max(1, degree * 8));
        var batchSize = (units.Count + batchCount - 1) / batchCount;
        batchCount = (units.Count + batchSize - 1) / batchSize;
        var loads = new InputLoad?[batchCount];
        try
        {
            Parallel.For(0, batchCount, new ParallelOptions
            {
                MaxDegreeOfParallelism = degree,
                CancellationToken = cancellationToken,
            }, batch =>
            {
                var load = root.CreateChild();
                loads[batch] = load;
                var start = checked(batch * batchSize);
                var end = Math.Min(units.Count, start + batchSize);
                for (var i = start; i < end; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var unit = units[i];
                    using var slice = source.Slice(unit.Offset, unit.Length);
                    ExpandStack(load, new OpenWork(slice, load.RootPath, null, null, null,
                        SourceOffset: unit.Offset, SourceLength: unit.Length, NodeOffset: 0, NodeSize: unit.Length),
                        cancellationToken);
                }
            });
        }
        catch
        {
            foreach (var load in loads) load?.Dispose();
            throw;
        }
        try
        {
            foreach (var load in loads) if (load is not null) root.Adopt(load);
        }
        catch
        {
            foreach (var load in loads) load?.Dispose();
            throw;
        }
    }

    private void ExpandStack(InputLoad root, OpenWork initial, CancellationToken cancellationToken)
    {
        var pending = new Stack<OpenWork>();
        pending.Push(initial);
        var context = new ContainerReadContext(Cache, root.Diagnostics, root.AddTrace);
        while (pending.TryPop(out var work))
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                // Streaming resources (.resS/.resource) are opaque payloads, never SerializedFiles.
                // Probing arbitrary payload bytes can accidentally satisfy the SerializedFile shape,
                // so exclude them before detection instead of misreporting a version/endianness error.
                var streamingResource = IsStreamingResource(work.ContainerPath ?? work.Source.Name);
                var kind = streamingResource ? FileKind.Unknown : FileProbe.Detect(work.Source);
                if (kind == FileKind.SerializedFile)
                {
                    OpenSerializedFile(root, work, cancellationToken);
                    continue;
                }
                IContainerHandler? selected = null;
                foreach (var handler in Plugin.Containers)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (handler.CanOpen(work.Source)) { selected = handler; break; }
                }
                if (selected is not null)
                {
                    var container = selected.Open(work.Source, context, cancellationToken);
                    if (container.InputLength <= 0 || container.InputLength > work.Source.Length)
                    {
                        // Validate before the root owns it; a rejected container must release its
                        // cache block and handles now, not when the whole root is finally released.
                        container.Dispose();
                        throw new InvalidDataException("Container input length is invalid.");
                    }
                    root.Own(container);
                    // Ancestor inputs of this expansion: a node that re-exposes any of them can
                    // never make progress, and slice views are detected by byte range rather than
                    // object identity (a container node always creates a new slice object).
                    var ancestorInputs = new SourceChain(work.InputChain, work.Source);
                    var topLevel = work.ContainerPath is null;
                    var unitLength = topLevel ? container.InputLength : work.SourceLength;
                    if (container.InputLength < work.Source.Length)
                    {
                        var remainder = work.Source.Slice(container.InputLength, work.Source.Length - container.InputLength);
                        pending.Push(work with
                        {
                            Source = remainder,
                            SequenceOffset = checked(work.SequenceOffset + container.InputLength),
                            InputChain = ancestorInputs,
                            SourceOffset = topLevel
                                ? checked(work.SourceOffset + container.InputLength)
                                : work.SourceOffset,
                            SourceLength = topLevel ? remainder.Length : work.SourceLength,
                            NodeOffset = topLevel ? 0 : work.NodeOffset,
                            NodeSize = topLevel ? remainder.Length : work.NodeSize,
                        });
                    }
                    var versionHint = container is UnityFsBundle bundle ? bundle.Header.UnityRevision : work.UnityVersionHint;
                    var parentSuffix = LocationSuffix(work);
                    var containers = new ContainerChain(work.ContainerChain, container);
                    for (var index = container.Nodes.Count - 1; index >= 0; index--)
                    {
                        var node = container.Nodes[index];
                        var child = container.OpenNode(index);
                        if (ancestorInputs.Repeats(child))
                            throw new InvalidDataException("Container node re-exposes an ancestor input range.");
                        // Append a link instead of concatenating one string per node; display paths
                        // are only materialized for files and diagnostics that actually need them.
                        pending.Push(new(child, work.RootPath, node.Path, container, versionHint,
                            new LocationChain(parentSuffix, node.Path), InputChain: ancestorInputs,
                            ContainerChain: containers, SourceOffset: work.SourceOffset, SourceLength: unitLength,
                            NodeOffset: node.Offset, NodeSize: node.Size));
                    }
                }
                else if (!streamingResource)
                {
                    root.Diagnostics.Warning($"File kind '{kind}' has no matching container capability in the selected plugin.", DisplayPath(work));
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) when (IsInputFailure(ex))
            {
                root.Diagnostics.Add(new(DiagnosticSeverity.Error, $"Opening container/index failed: {ex.Message}", DisplayPath(work), work.SequenceOffset, Exception: ex));
            }
        }
    }

    private void OpenSerializedFile(InputLoad root, OpenWork work, CancellationToken cancellationToken)
    {
        var options = Plugin.SerializedFilePolicy.GetOptions(work.Source, work.UnityVersionHint) with
        {
            TypeTreeCache = _typeTreeCache,
        };
        // A plugin's mandatory version wins; otherwise the host's session-only override replaces
        // every file's own version string.
        var versionOverride = Plugin.FixedUnityVersion ?? _unityVersionOverride;
        if (versionOverride is not null)
        {
            options = options with { UnityVersionOverride = versionOverride };
        }
        var index = SerializedFileIndex.Open(work.Source, root.Diagnostics, options, cancellationToken);
        root.Own(index);
        var displayPath = DisplayPath(work);
        root.AddTrace(new(Plugin.SerializedFilePolicy.Name, displayPath, work.Source.Length, work.Source.Length,
            Detail: $"version={index.UnityVersion}, types={index.Types.Count}, objects={index.Objects.Count}, classCodec={options.ClassIdDecoder?.Name ?? "none"}"));
        var locator = new AssetLocator(work.RootPath, work.SourceOffset, work.SourceLength,
            work.ContainerPath, work.NodeOffset, work.NodeSize);
        root.Files.Add(new AssetFile(displayPath, work.RootPath, work.ContainerPath, index, work.Container,
            pathName => root.ResolveExternal(pathName, work.ContainerChain), Plugin.Hints, Plugin.Exporters,
            Plugin.HintProvider, Plugin.Previews, _typePlugins, TextureDecoding, locator));
    }

    private void CommitFiles(PendingFiles pending, DiagnosticBag? diagnostics, CancellationToken cancellationToken)
    {
        lock (_ownershipGate)
        {
            ThrowIfOperationCanceled(cancellationToken);
            _owned.EnsureCapacity(ArrayCapacity.Length(checked((long)_owned.Count + pending.Roots.Length)));
            foreach (var root in pending.Roots)
            {
                if (root is null) continue;
                MergeTrace(root.Diagnostics);
                if (root.Files.Count == 0) continue;
                _owned.Add(root);
                root.Transferred = true;
            }
            if (diagnostics is not null) MergeTrace(diagnostics);
            Volatile.Write(ref _files, pending.Snapshot);
        }
    }

    private static bool IsInputFailure(Exception exception)
        => exception is InvalidDataException or NotSupportedException or IOException or ArgumentException or
            OverflowException or UnauthorizedAccessException;

    private static string DisplayPath(OpenWork work)
    {
        var suffix = LocationSuffix(work);
        return suffix is null ? work.RootPath : work.RootPath + " -> " + JoinSuffix(suffix);
    }
    private static LocationChain? LocationSuffix(OpenWork work)
        => work.SequenceOffset == 0
            ? work.Suffix
            : new LocationChain(work.Suffix, $"[container @0x{work.SequenceOffset:X}]");

    /// <summary>Materializes a suffix chain only when a caller actually needs the full path.</summary>
    private static string JoinSuffix(LocationChain suffix)
    {
        var segments = new List<string>();
        for (LocationChain? current = suffix; current is not null; current = current.Parent) segments.Add(current.Text);
        if (segments.Count == 1) return segments[0];
        segments.Reverse();
        return string.Join(" -> ", segments);
    }
    private static bool IsStreamingResource(string path)
        => path.EndsWith(".resS", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".resource", StringComparison.OrdinalIgnoreCase);
    private static string FileNameOf(string path)
    {
        var index = path.AsSpan().LastIndexOfAny('/', '\\');
        return index < 0 ? path : path[(index + 1)..];
    }

    private sealed class PendingFiles(InputLoad?[] roots, FileSnapshot snapshot) : IDisposable
    {
        public InputLoad?[] Roots { get; } = roots;
        public FileSnapshot Snapshot { get; } = snapshot;
        public void Dispose()
        {
            foreach (var root in Roots)
                if (root is { Transferred: false }) root.Dispose();
        }
    }

    /// <summary>One root's resources never enter a shared List from parallel opening workers.</summary>
    private sealed class InputLoad(string path, Func<string, string?>? externalPathLookup = null) : IDisposable
    {
        private readonly Func<string, string?>? _externalPathLookup = externalPathLookup;
        private readonly Lock _gate = new();
        private readonly List<IDisposable> _resources = [];
        private readonly Dictionary<IAssetContainer, NodeLookup> _nodeLookups = new(ReferenceEqualityComparer.Instance);
        private readonly List<InputLoad> _children = [];
        private bool _disposed;
        public string RootPath { get; set; } = path;
        public List<AssetFile> Files { get; } = [];
        public DiagnosticBag Diagnostics { get; } = new();
        public void AddTrace(TraceEvent traceEvent) => Diagnostics.AddTrace(traceEvent);
        public bool Transferred { get; set; }

        /// <summary>A per-batch load with the same root path/external lookup; merged in unit order.</summary>
        public InputLoad CreateChild() => new(RootPath, _externalPathLookup);

        /// <summary>
        /// Moves a child batch's files and resource ownership into this root. Files stay in child
        /// order and diagnostics are merged in the same order, so parallel expansion is equivalent
        /// to the sequential walk.
        /// </summary>
        public void Adopt(InputLoad child)
        {
            ArgumentNullException.ThrowIfNull(child);
            if (ReferenceEquals(child, this)) return;
            var adopted = false;
            lock (_gate)
            {
                if (!_disposed)
                {
                    lock (child._gate)
                    {
                        if (!child._disposed)
                        {
                            // Files are merged in unit order; the child keeps its resources and node
                            // lookups because AssetFile external resolvers and lazily opened nodes
                            // still capture this child. The parent disposes the child with the root.
                            Files.AddRange(child.Files);
                            child.Files.Clear();
                            _children.Add(child);
                            child.Transferred = true;
                            adopted = true;
                        }
                    }
                }
            }
            ObjectDisposedException.ThrowIf(!adopted, this);
            Diagnostics.MergeFrom(child.Diagnostics);
        }

        public void Own(IDisposable resource)
        {
            lock (_gate)
            {
                if (!_disposed)
                {
                    _resources.Add(resource);
                    return;
                }
            }
            resource.Dispose();
            throw new ObjectDisposedException(nameof(AssetSession));
        }

        public IRandomAccessSource? ResolveExternal(string pathName, ContainerChain? containers)
        {
            var fileName = FileNameOf(pathName);
            // Own container first, then the containers that enclose it; a nested container (for
            // example a bundle inside UnityWebData) may reference a sibling node of its parent.
            for (var current = containers; current is not null; current = current.Parent)
            {
                if (FindNode(current.Container, pathName, fileName) is { } nodeIndex)
                    return current.Container.OpenNode(nodeIndex);
            }

            var directory = Path.GetDirectoryName(RootPath);
            if (directory is not null)
            {
                foreach (var candidateName in CandidateNames(pathName, fileName))
                {
                    if (TryOpenFile(directory, candidateName) is { } source) return source;
                }

                var parent = Path.GetDirectoryName(directory);
                if (parent is not null)
                {
                    foreach (var candidateName in CandidateNames(pathName, fileName))
                    {
                        if (TryOpenFile(parent, candidateName) is { } source) return source;
                    }
                }
            }

            var known = _externalPathLookup?.Invoke(pathName);
            if (known is null && !string.Equals(pathName, fileName, StringComparison.Ordinal))
                known = _externalPathLookup?.Invoke(fileName);
            if (known is not null && TryOpenFile(known) is { } knownSource) return knownSource;
            return null;
        }

        /// <summary>
        /// Node tables are immutable, so each container pays for its lookup tables at most once.
        /// Both keys keep first-declaration wins, reproducing the previous ascending node scan.
        /// </summary>
        private int? FindNode(IAssetContainer container, string pathName, string fileName)
        {
            NodeLookup lookup;
            lock (_gate)
            {
                if (!_nodeLookups.TryGetValue(container, out var stored))
                {
                    stored = BuildNodeLookup(container);
                    _nodeLookups.Add(container, stored);
                }
                lookup = stored;
            }
            var byPath = lookup.ByPath.TryGetValue(pathName, out var pathIndex) ? pathIndex : int.MaxValue;
            var byFileName = lookup.ByFileName.TryGetValue(fileName, out var fileIndex) ? fileIndex : int.MaxValue;
            var best = Math.Min(byPath, byFileName);
            return best == int.MaxValue ? null : best;
        }

        private static NodeLookup BuildNodeLookup(IAssetContainer container)
        {
            var nodes = container.Nodes;
            var byPath = new Dictionary<string, int>(nodes.Count, StringComparer.OrdinalIgnoreCase);
            var byFileName = new Dictionary<string, int>(nodes.Count, StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < nodes.Count; i++)
            {
                var nodePath = nodes[i].Path;
                byPath.TryAdd(nodePath, i);
                byFileName.TryAdd(FileNameOf(nodePath), i);
            }
            return new(byPath, byFileName);
        }

        private static IEnumerable<string> CandidateNames(string pathName, string fileName)
        {
            if (!string.Equals(pathName, fileName, StringComparison.Ordinal) && !Path.IsPathRooted(pathName))
                yield return pathName;
            yield return fileName;
        }

        private UnityAssetExplorer.Core.IO.FileSource? TryOpenFile(string directory, string name)
        {
            try { return TryOpenFile(Path.Combine(directory, name)); }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                return null;
            }
        }

        private UnityAssetExplorer.Core.IO.FileSource? TryOpenFile(string candidate)
        {
            try
            {
                if (!File.Exists(candidate)) return null;
                var source = FileSource.Open(candidate);
                Own(source);
                return source;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                return null;
            }
        }

        private sealed record NodeLookup(Dictionary<string, int> ByPath, Dictionary<string, int> ByFileName);

        public void Dispose()
        {
            IDisposable[] resources;
            InputLoad[] children;
            lock (_gate)
            {
                if (_disposed) return;
                _disposed = true;
                resources = _resources.ToArray();
                _resources.Clear();
                children = _children.ToArray();
                _children.Clear();
                _nodeLookups.Clear();
                Files.Clear();
            }
            foreach (var child in children) child.Dispose();
            DisposeResources(resources, Diagnostics);
        }
    }

    /// <summary>Persistent location suffix; node names are linked, never concatenated per node.</summary>
    private sealed class LocationChain(LocationChain? parent, string text)
    {
        public LocationChain? Parent { get; } = parent;
        public string Text { get; } = text;
    }

    /// <summary>Container inputs above one work item; rejects graphs that re-expose their input.</summary>
    private sealed class SourceChain(SourceChain? parent, IRandomAccessSource source)
    {
        public SourceChain? Parent { get; } = parent;
        public IRandomAccessSource Source { get; } = source;

        public bool Repeats(IRandomAccessSource candidate)
        {
            for (SourceChain? current = this; current is not null; current = current.Parent)
                if (SourceIdentity.SameRange(current.Source, candidate)) return true;
            return false;
        }
    }

    /// <summary>
    /// Containers enclosing one work item, innermost first. Streamed resources (AudioClip/
    /// Texture2D <c>.resource</c>) are resolved by name through this chain before the filesystem,
    /// so a file inside a nested container can reach a sibling node of its parent container.
    /// </summary>
    private sealed class ContainerChain(ContainerChain? parent, IAssetContainer container)
    {
        public ContainerChain? Parent { get; } = parent;
        public IAssetContainer Container { get; } = container;
    }

    private readonly record struct OpenWork(IRandomAccessSource Source, string RootPath, string? ContainerPath,
        IAssetContainer? Container, string? UnityVersionHint, LocationChain? Suffix = null, long SequenceOffset = 0,
        SourceChain? InputChain = null, ContainerChain? ContainerChain = null, long SourceOffset = 0,
        long SourceLength = 0, long NodeOffset = 0, long NodeSize = 0);
}



