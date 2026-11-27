using System.Runtime.InteropServices;
using UnityAssetExplorer.Core.Assets.Common;
using UnityAssetExplorer.Core.IO.Buffers;

namespace UnityAssetExplorer.Core.Session;

/// <summary>
/// A flat, deterministic view of every serialized object the session has indexed.
/// </summary>
public sealed partial class AssetCatalog
{
    private readonly AssetEntry[] _entries;
    private readonly IReadOnlyList<AssetEntry> _entryView;
    private readonly AssetFile[] _files;
    private readonly IReadOnlyList<AssetFile> _fileView;
    private readonly FileIndex[] _fileIndexes;
    private readonly Dictionary<AssetFile, FileIndex> _byFile;
    private readonly Lazy<Dictionary<long, AssetEntry>> _byPathId;
    private readonly Dictionary<string, FileNameMatches> _filesByName;
    private readonly IReadOnlyList<(int ClassId, string TypeName, int Count)> _typeSummary;

    public IReadOnlyList<IInlineAssetTextProvider> InlineTextProviders { get; }

    internal AssetCatalog(IEnumerable<AssetFile> files, CancellationToken cancellationToken = default)
        : this(files, null, cancellationToken)
    {
    }

    internal AssetCatalog(IEnumerable<AssetFile> files, IProgress<AssetLoadProgress>? progress,
        CancellationToken cancellationToken = default)
        : this(files, Environment.ProcessorCount, new AssetLoadProgressReporter(), progress, cancellationToken)
    {
    }

    internal AssetCatalog(IEnumerable<AssetFile> files, int maxDegreeOfParallelism,
        AssetLoadProgressReporter reporter, IProgress<AssetLoadProgress>? progress,
        CancellationToken cancellationToken,
        IReadOnlyList<IInlineAssetTextProvider>? inlineTextProviders = null)
    {
        ArgumentNullException.ThrowIfNull(files);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxDegreeOfParallelism);
        InlineTextProviders = inlineTextProviders ?? [];
        // Copy even an array input: the index below is frozen from this snapshot, so the caller
        // must not be able to mutate the catalog through its own array afterwards.
        _files = [.. files];
        _fileView = Array.AsReadOnly(_files);
        var phase = reporter.Begin(progress, AssetLoadStage.BuildingCatalog, _files.Length, "catalog.object-indexes");
        cancellationToken.ThrowIfCancellationRequested();
        var starts = new int[_files.Length];
        long count = 0;
        for (var i = 0; i < _files.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ArgumentNullException.ThrowIfNull(_files[i]);
            starts[i] = ArrayCapacity.Length(count);
            count = checked(count + _files[i].Index.Objects.Count);
        }
        _entries = new AssetEntry[ArrayCapacity.Length(count)];
        _entryView = Array.AsReadOnly(_entries);
        _fileIndexes = new FileIndex[_files.Length];
        Parallel.For(0, _files.Length, new ParallelOptions
        {
            MaxDegreeOfParallelism = maxDegreeOfParallelism,
            CancellationToken = cancellationToken,
        }, i =>
        {
            _fileIndexes[i] = new FileIndex(_files[i], i, _entries, starts[i], cancellationToken);
            phase.Complete(_files[i].DisplayPath);
        });

        _byFile = new(_files.Length, ReferenceEqualityComparer.Instance);
        _byPathId = new(BuildGlobalFirstMatches, LazyThreadSafetyMode.ExecutionAndPublication);
        var names = new Dictionary<string, FileNameBuilder>(_files.Length, StringComparer.OrdinalIgnoreCase);
        var types = new Dictionary<int, (int ClassId, string TypeName, int Count)>();
        foreach (var file in _fileIndexes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!_byFile.TryAdd(file.File, file))
                throw new InvalidOperationException(
                    $"The asset file '{file.File.DisplayPath}' appears more than once in the same catalog.");
            ref var matches = ref CollectionsMarshal.GetValueRefOrAddDefault(names, file.Name, out var present);
            if (!present) matches.First = file;
            else
            {
                matches.Additional ??= [];
                matches.Additional.Add(file);
            }
            foreach (var pair in file.ByClass)
            {
                if (types.TryGetValue(pair.Key, out var summary))
                    types[pair.Key] = (pair.Key, summary.TypeName, checked(summary.Count + pair.Value.Entries.Length));
                else
                    types.Add(pair.Key, (pair.Key, pair.Value.Entries[0].TypeName, pair.Value.Entries.Length));
            }
        }
        _filesByName = new(names.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var pair in names) _filesByName.Add(pair.Key, new(pair.Value.First!, pair.Value.Additional?.ToArray()));
        var summaryArray = new (int ClassId, string TypeName, int Count)[types.Count];
        types.Values.CopyTo(summaryArray, 0);
        Array.Sort(summaryArray, static (a, b) =>
        {
            var comparison = StringComparer.OrdinalIgnoreCase.Compare(a.TypeName, b.TypeName);
            return comparison != 0 ? comparison : a.ClassId.CompareTo(b.ClassId);
        });
        _typeSummary = Array.AsReadOnly(summaryArray);
        cancellationToken.ThrowIfCancellationRequested();
        phase.Finish();

        // All file/name/object dictionaries are now immutable. Resolve can use independently
        // populated external arrays after this barrier without concurrent dictionary mutation.
        ResolveExternalFiles(maxDegreeOfParallelism, reporter, progress, cancellationToken);
    }

    public IReadOnlyList<AssetEntry> Entries => _entryView;
    public IReadOnlyList<AssetFile> Files => _fileView;
    public int Count => _entries.Length;

    public IEnumerable<AssetEntry> OfClass(int classId)
    {
        foreach (var file in _fileIndexes)
            if (file.ByClass.TryGetValue(classId, out var bucket))
                foreach (var entry in bucket.Entries) yield return entry;
    }

    /// <summary>Lightweight entries in this file's original serialized object-table order.</summary>
    public IReadOnlyList<AssetEntry> GetEntries(AssetFile file)
    {
        ArgumentNullException.ThrowIfNull(file);
        return _byFile.TryGetValue(file, out var index) ? index.Entries : Array.Empty<AssetEntry>();
    }

    /// <summary>Uses the already prepared file/class index; never hydrates resource payloads.</summary>
    public IEnumerable<AssetEntry> OfClass(int classId, AssetFile file)
    {
        ArgumentNullException.ThrowIfNull(file);
        return _byFile.TryGetValue(file, out var index) && index.ByClass.TryGetValue(classId, out var bucket)
            ? bucket.View : Array.Empty<AssetEntry>();
    }

    /// <summary>
    /// Owner-qualified lookups use the prepared per-file index. The optional global first-match
    /// index is created once, from metadata only, on the first unqualified lookup.
    /// </summary>
    public AssetEntry? Find(long pathId, AssetFile? file = null)
    {
        if (file is not null)
            return _byFile.TryGetValue(file, out var index) ? index.ByPathId.GetValueOrDefault(pathId) : null;
        return _byPathId.Value.GetValueOrDefault(pathId);
    }

    /// <summary>Applies a name recovered by an explicit extension; the entry must belong to this catalog.</summary>
    public void SetAssetName(AssetEntry entry, string name)
    {
        ArgumentNullException.ThrowIfNull(entry); ArgumentNullException.ThrowIfNull(name);
        if (!ReferenceEquals(Find(entry.PathId, entry.File), entry))
            throw new ArgumentException("The entry does not belong to this catalog.", nameof(entry));
        entry.SetName(name);
    }

    /// <summary>
    /// The project-relative asset path declared by an <c>AssetBundle.m_Container</c>, or
    /// <see langword="null"/> when the object is not listed in one.
    /// </summary>
    public string? GetContainerPath(AssetEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return _byFile.TryGetValue(entry.File, out var file) ? file.ContainerPaths?.GetValueOrDefault(entry.PathId) : null;
    }

    /// <summary>
    /// Resolves a pointer to a catalog entry. <paramref name="owner"/> is the file the pointer was
    /// read from; a non-zero <see cref="PPtr.FileId"/> indexes that file's externals (1-based).
    /// </summary>
    public AssetEntry? Resolve(PPtr pptr, AssetFile owner)
    {
        ArgumentNullException.ThrowIfNull(owner);

        if (pptr.PathId == 0)
        {
            return null;
        }

        if (pptr.FileId == 0)
        {
            return Find(pptr.PathId, owner);
        }

        if (pptr.FileId < 0 || pptr.FileId > owner.Index.Externals.Count)
        {
            return null;
        }

        if (!_byFile.TryGetValue(owner, out var index)) return null;
        var file = index.ExternalFiles[pptr.FileId - 1];
        return file is null ? null : Find(pptr.PathId, file);
    }

    public IReadOnlyList<(int ClassId, string TypeName, int Count)> SummarizeByType()
        => _typeSummary;

    private Dictionary<long, AssetEntry> BuildGlobalFirstMatches()
    {
        long capacity = 0;
        foreach (var file in _fileIndexes) capacity = checked(capacity + file.ByPathId.Count);
        var firstMatches = new Dictionary<long, AssetEntry>(ArrayCapacity.Length(capacity));
        foreach (var file in _fileIndexes)
            foreach (var pair in file.ByPathId) firstMatches.TryAdd(pair.Key, pair.Value);
        return firstMatches;
    }

    private static string FileNameOf(string path)
    {
        var index = path.AsSpan().LastIndexOfAny('/', '\\');
        return index < 0 ? path : path[(index + 1)..];
    }
}
