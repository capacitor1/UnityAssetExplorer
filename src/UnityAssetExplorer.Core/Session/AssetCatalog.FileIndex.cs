using System.Collections;
using UnityAssetExplorer.Core.Formats.SerializedFile;

namespace UnityAssetExplorer.Core.Session;

public sealed partial class AssetCatalog
{
    /// <summary>Built by one worker, then read only after the indexing barrier.</summary>
    private sealed class FileIndex
    {
        public FileIndex(AssetFile file, int ordinal, AssetEntry[] entries, int start,
            CancellationToken cancellationToken)
        {
            File = file;
            Ordinal = ordinal;
            Name = FileNameOf(file.ContainerPath ?? file.DisplayPath);
            Entries = new EntryRange(entries, start, file.Index.Objects.Count);
            ByPathId = new(file.Index.Objects.Count);
            ByClass = [];
            ExternalFiles = new AssetFile?[file.Index.Externals.Count];
            for (var i = 0; i < file.Index.Objects.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var info = file.Index.Objects[i];
                var entry = new AssetEntry(file, info);
                entries[start + i] = entry;
                // Preserve first-match semantics for malformed duplicate path IDs while retaining
                // every row in Entries, so model plans can still diagnose the duplicates.
                ByPathId.TryAdd(info.PathId, entry);
                if (!ByClass.TryGetValue(info.ClassId, out var bucket))
                {
                    bucket = new ClassBucket();
                    ByClass.Add(info.ClassId, bucket);
                }
                bucket.Count++;
            }
            foreach (var bucket in ByClass.Values) bucket.Allocate();
            for (var i = 0; i < Entries.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var entry = Entries[i];
                var bucket = ByClass[entry.ClassId];
                bucket.Entries[bucket.Next++] = entry;
            }
        }

        public AssetFile File { get; }
        public int Ordinal { get; }
        public string Name { get; }
        public EntryRange Entries { get; }
        public Dictionary<long, AssetEntry> ByPathId { get; }
        public Dictionary<int, ClassBucket> ByClass { get; }
        public AssetFile?[] ExternalFiles { get; }
        public Dictionary<long, string>? ContainerPaths { get; set; }
    }

    private sealed class ClassBucket
    {
        public int Count;
        public int Next;
        public AssetEntry[] Entries { get; private set; } = [];
        public IReadOnlyList<AssetEntry> View { get; private set; } = Array.Empty<AssetEntry>();

        public void Allocate()
        {
            Entries = new AssetEntry[Count];
            View = Array.AsReadOnly(Entries);
        }
    }

    /// <summary>Disjoint ranges share one preallocated flat array without copying per-file entries.</summary>
    private sealed class EntryRange(AssetEntry[] entries, int start, int count) : IReadOnlyList<AssetEntry>
    {
        public int Count => count;
        public AssetEntry this[int index]
        {
            get
            {
                if ((uint)index >= (uint)count) throw new ArgumentOutOfRangeException(nameof(index));
                return entries[start + index];
            }
        }

        public IEnumerator<AssetEntry> GetEnumerator()
        {
            for (var i = 0; i < count; i++) yield return entries[start + i];
        }
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private void ResolveExternalFiles(int maxDegreeOfParallelism, AssetLoadProgressReporter reporter,
        IProgress<AssetLoadProgress>? progress, CancellationToken cancellationToken)
    {
        var phase = reporter.Begin(progress, AssetLoadStage.ResolvingDependencies, _files.Length, "catalog.external-files");
        Parallel.For(0, _fileIndexes.Length, new ParallelOptions
        {
            MaxDegreeOfParallelism = maxDegreeOfParallelism,
            CancellationToken = cancellationToken,
        }, i =>
        {
            var file = _fileIndexes[i];
            for (var externalIndex = 0; externalIndex < file.ExternalFiles.Length; externalIndex++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                file.ExternalFiles[externalIndex] = FindExternalFile(file.File, file.File.Index.Externals[externalIndex]);
            }
            phase.Complete(file.File.DisplayPath);
        });
        cancellationToken.ThrowIfCancellationRequested();
        phase.Finish();
    }

    private AssetFile? FindExternalFile(AssetFile owner, ExternalReference external)
    {
        _filesByName.TryGetValue(external.FileName, out var named);
        var pathName = FileNameOf(external.PathName);
        FileNameMatches pathMatches = default;
        if (!string.Equals(pathName, external.FileName, StringComparison.OrdinalIgnoreCase))
            _filesByName.TryGetValue(pathName, out pathMatches);

        // Both frozen candidate sequences are ordered by request/file ordinal. Merge them in place
        // instead of allocating and sorting a List for every external reference.
        var namedIndex = 0;
        var pathIndex = 0;
        AssetFile? fallback = null;
        while (namedIndex < named.Count || pathIndex < pathMatches.Count)
        {
            var takeNamed = pathIndex >= pathMatches.Count ||
                (namedIndex < named.Count && named[namedIndex].Ordinal < pathMatches[pathIndex].Ordinal);
            var file = takeNamed ? named[namedIndex++].File : pathMatches[pathIndex++].File;
            if (ReferenceEquals(file, owner)) continue;
            if (ReferenceEquals(file.Bundle, owner.Bundle)) return file;
            fallback ??= file;
        }
        return fallback;
    }

    private struct FileNameBuilder
    {
        public FileIndex? First;
        public List<FileIndex>? Additional;
    }

    /// <summary>The usual unique CAB needs neither a List nor a singleton candidate array.</summary>
    private readonly struct FileNameMatches(FileIndex first, FileIndex[]? additional)
    {
        public int Count => first is null ? 0 : 1 + (additional?.Length ?? 0);
        public FileIndex this[int index] => index == 0 ? first : additional![index - 1];
    }
}
