using UnityAssetExplorer.Core.Diagnostics;
using UnityAssetExplorer.Core.IO;
using UnityAssetExplorer.Core.IO.Buffers;

namespace UnityAssetExplorer.Core.Session;

public sealed partial class AssetSession
{
    /// <summary>
    /// Opens source ranges as independent container units. One source file is opened once and each
    /// range is expanded from a non-owning slice, so map export never re-expands a concatenated
    /// file that contains unrelated bundles.
    /// </summary>
    public IReadOnlyList<AssetFile> LoadRanges(IReadOnlyList<AssetSourceRange> ranges,
        int? maxDegreeOfParallelism = null, IProgress<AssetLoadProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(ranges);
        var degree = ResolveDegree(maxDegreeOfParallelism);
        using var operation = BeginOperation(cancellationToken);
        var groups = BuildRangeGroups(ranges);
        var roots = new InputLoad?[groups.Count];
        var phase = _progressReporter.Begin(progress, AssetLoadStage.Opening, groups.Count, "session.source-ranges");
        try
        {
            Parallel.For(0, groups.Count, new ParallelOptions
            {
                MaxDegreeOfParallelism = degree,
                CancellationToken = operation.Token,
            }, index =>
            {
                operation.Token.ThrowIfCancellationRequested();
                var group = groups[index];
                var root = new InputLoad(group.SourcePath);
                roots[index] = root;
                phase.Start(root.RootPath);
                try
                {
                    using var source = FileSource.Open(group.SourcePath);
                    root.Own(source);
                    foreach (var range in group.Ranges)
                    {
                        operation.Token.ThrowIfCancellationRequested();
                        if (range.Offset < 0 || range.Length <= 0 ||
                            range.Offset > source.Length || range.Length > source.Length - range.Offset)
                        {
                            root.Diagnostics.Add(new(DiagnosticSeverity.Error,
                                $"Source range {range.Offset}+{range.Length} is outside '{group.SourcePath}' ({source.Length} bytes).",
                                group.SourcePath));
                            continue;
                        }

                        using var slice = source.Slice(range.Offset, range.Length);
                        ExpandStack(root, new OpenWork(slice, root.RootPath, null, null, null,
                            SequenceOffset: range.Offset, SourceOffset: range.Offset, SourceLength: range.Length,
                            NodeOffset: 0, NodeSize: range.Length), operation.Token);
                    }
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) when (IsInputFailure(ex))
                {
                    root.Diagnostics.Add(new(DiagnosticSeverity.Error,
                        $"Opening source range failed: {ex.Message}", root.RootPath, Exception: ex));
                }
                phase.Complete(root.RootPath);
            });

            var existing = Volatile.Read(ref _files).Items;
            long count = existing.Length;
            foreach (var root in roots)
            {
                operation.Token.ThrowIfCancellationRequested();
                count = checked(count + (root?.Files.Count ?? 0));
            }

            var files = new AssetFile[ArrayCapacity.Length(count)];
            existing.CopyTo(files, 0);
            var offset = existing.Length;
            foreach (var root in roots)
            {
                operation.Token.ThrowIfCancellationRequested();
                if (root is null) continue;
                root.Files.CopyTo(files, offset);
                offset += root.Files.Count;
            }

            phase.Finish();
            if (phase.ObserverFailure is { } observerFailure)
            {
                _diagnostics.Error("The load-progress observer failed; loading continued.",
                    exception: observerFailure);
            }

            using var pending = new PendingFiles(roots, new FileSnapshot(files));
            CommitFiles(pending, null, operation.Token);
            return pending.Snapshot.View;
        }
        catch
        {
            foreach (var root in roots) root?.Dispose();
            throw;
        }
    }

    private static List<RangeGroup> BuildRangeGroups(IReadOnlyList<AssetSourceRange> ranges)
    {
        var groups = new List<RangeGroup>();
        var byPath = new Dictionary<string, RangeGroup>(StringComparer.OrdinalIgnoreCase);
        foreach (var range in ranges)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(range.SourcePath);
            var fullPath = Path.GetFullPath(range.SourcePath);
            if (!byPath.TryGetValue(fullPath, out var group))
            {
                group = new RangeGroup(fullPath, []);
                byPath.Add(fullPath, group);
                groups.Add(group);
            }
            group.Ranges.Add(range with { SourcePath = fullPath });
        }
        return groups;
    }

    private sealed class RangeGroup(string sourcePath, List<AssetSourceRange> ranges)
    {
        public string SourcePath { get; } = sourcePath;
        public List<AssetSourceRange> Ranges { get; } = ranges;
    }
}
