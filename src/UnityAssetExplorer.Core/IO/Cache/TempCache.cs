using UnityAssetExplorer.Core.Diagnostics;

namespace UnityAssetExplorer.Core.IO.Cache;

public sealed record CacheStorageSnapshot(int Entries, int DiskBlocks, long ResidentBytes, long DiskBytes,
    IReadOnlyList<string> BlockPaths)
{
    /// <summary>Diagnostic count of lazily opened reader handles across live disk blocks.</summary>
    public int ReadHandles { get; init; }
    /// <summary>Live player-facing physical files that coexist with block extents in this session.</summary>
    public int Files { get; init; }
}

/// <summary>
/// Session-local virtual storage. Logical keys resolve through an Offset-Length table, not files.
/// Releasing an entry leaves its extent untouched; a block is deleted only when its final entry dies.
/// Decoded asset data is always disk-backed: only the key table and block metadata stay resident.
/// </summary>
public sealed partial class TempCache : IDisposable
{
    /// <summary>Hard filesystem bound for one cache block file (16 TB decimal).</summary>
    public const long MaxSingleCacheFileBytes = 16_000_000_000_000;

    private readonly Lock _gate = new();
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    // Includes unregistered entries whose owners are still alive, so Dispose can invalidate them too.
    private readonly HashSet<Entry> _liveEntries = [];
    private readonly List<Block> _blocks = [];
    private readonly HashSet<TempCacheFile> _files = [];
    private readonly WriteLaneState[] _writeLanes;
    private readonly FileStream? _sessionLock;
    private long _keyCounter;
    private long _blockCounter;
    private long _totalBytes;
    private volatile bool _disposed;

    public TempCache(CacheOptions? options = null)
    {
        Options = options ?? CacheOptions.Default;
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(Options.DiskBlockRolloverSize);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(Options.WriteLaneCount);
        ArgumentOutOfRangeException.ThrowIfNegative(Options.ReadStreamCount);
        _writeLanes = new WriteLaneState[Options.WriteLaneCount];
        for (var index = 0; index < _writeLanes.Length; index++) _writeLanes[index] = new(this, index);
        SessionId = DateTime.UtcNow.ToString("yyyyMMddHHmmss", System.Globalization.CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N");
        SessionDirectory = Path.Combine(Options.Root, "sessions", SessionId);
        Directory.CreateDirectory(SessionDirectory);
        _sessionLock = TryAcquireSessionLock(SessionDirectory, Options.DeleteSessionOnExit);
        if (Options.DeleteSessionOnExit) ReclaimStaleSessions();
    }
    public CacheOptions Options { get; }
    public string SessionId { get; }
    public string SessionDirectory { get; }
    internal bool IsDisposed => _disposed;

    /// <summary>Creates a logical key, NOT a filesystem path. Use CreateWriteStream/OpenSource for it.</summary>
    public string CreateKey(string prefix)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(prefix);
        ObjectDisposedException.ThrowIf(_disposed, this);
        return $"cache://{SessionId}/{NextKeyIndex()}/{prefix}";
    }

    private long NextKeyIndex()
    {
        while (true)
        {
            var current = Volatile.Read(ref _keyCounter);
            var next = checked(current + 1);
            if (Interlocked.CompareExchange(ref _keyCounter, next, current) == current) return next;
        }
    }

    /// <summary>
    /// Creates one physical file inside this cache session for players that require a real path
    /// (media elements/decoders). It intentionally coexists with block extents rather than moving
    /// cache ownership to another folder. Dispose the lease to delete the file.
    /// </summary>
    public TempCacheFile CreateFile(string prefix, string? extension = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(prefix);
        var suffix = extension is null ? string.Empty : extension.Trim();
        if (suffix.Length > 0 && suffix[0] != '.') suffix = "." + suffix;
        if (suffix.Any(static c => !char.IsAsciiLetterOrDigit(c) && c != '.'))
            throw new ArgumentException("File extension must contain only letters, digits and '.'.",
                nameof(extension));

        var safePrefix = new string(prefix.Select(static c =>
            char.IsAsciiLetterOrDigit(c) || c is '-' or '_' ? c : '_').ToArray());
        if (safePrefix.Length == 0) safePrefix = "file";
        var directory = Path.Combine(SessionDirectory, "files");
        var path = Path.Combine(directory, $"{safePrefix}-{Guid.NewGuid():N}{suffix}");
        ObjectDisposedException.ThrowIf(_disposed, this);
        // Filesystem work stays outside the metadata lock; only registration is serialized.
        Directory.CreateDirectory(directory);
        using (File.Create(path)) { }
        var file = new TempCacheFile(this, path);
        lock (_gate)
        {
            if (_disposed)
            {
                // A concurrent Dispose already snapshotted the previous file list.
                try { File.Delete(path); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                throw new ObjectDisposedException(nameof(TempCache));
            }

            _files.Add(file);
            return file;
        }
    }

    /// <summary>
    /// A live session keeps this marker open without sharing; a crashed session leaves it closed,
    /// so an exclusive open is a reliable "owner is gone" signal on Windows. The marker also stores
    /// the owner's retention policy, so a session kept on purpose is never reclaimed by others.
    /// Failure to create the marker is tolerated: this session just becomes unreclaimable.
    /// </summary>
    private static FileStream? TryAcquireSessionLock(string directory, bool deleteOnExit)
    {
        try
        {
            var stream = new FileStream(Path.Combine(directory, "session.lock"), FileMode.Create,
                FileAccess.ReadWrite, FileShare.None, 1, FileOptions.None);
            try
            {
                var policy = deleteOnExit ? "delete"u8 : "keep"u8;
                stream.Write(policy);
                stream.Flush();
                return stream;
            }
            catch
            {
                stream.Dispose();
                throw;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>
    /// Removes session directories whose marker can be opened exclusively and that opted into
    /// deletion. Directories without a marker, or with any other policy, are never touched, so a
    /// starting session or an intentionally retained one can never lose its data.
    /// </summary>
    private void ReclaimStaleSessions()
    {
        try
        {
            var sessionsRoot = Path.Combine(Options.Root, "sessions");
            if (!Directory.Exists(sessionsRoot)) return;
            var policy = new byte[8];
            foreach (var directory in Directory.EnumerateDirectories(sessionsRoot))
            {
                if (string.Equals(directory, SessionDirectory, StringComparison.OrdinalIgnoreCase)) continue;
                var marker = Path.Combine(directory, "session.lock");
                try
                {
                    using var probe = new FileStream(marker, FileMode.Open, FileAccess.Read,
                        FileShare.None, 1, FileOptions.None);
                    var read = probe.Read(policy);
                    if (!policy.AsSpan(0, read).SequenceEqual("delete"u8)) continue;
                }
                catch (FileNotFoundException) { continue; }
                catch (DirectoryNotFoundException) { continue; }
                catch (IOException) { continue; }
                catch (UnauthorizedAccessException) { continue; }

                try { Directory.Delete(directory, recursive: true); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            // Reclaiming leftovers is opportunistic and must never fail cache creation.
        }
    }

    /// <summary>
    /// Returns where per-entry decoded media (audio preview WAVs, ...) lives inside this session.
    /// The directory is created on first use and removed with the session: the files are a decode
    /// cache, not user output, so they never outlive the session directory itself.
    /// </summary>
    public string GetMediaCacheDirectory()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var directory = Path.Combine(SessionDirectory, "media");
        Directory.CreateDirectory(directory);
        return directory;
    }

    internal void ReleaseFile(TempCacheFile file)
    {
        lock (_gate) _files.Remove(file);
        try { File.Delete(file.Path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    /// <summary>
    /// A contiguous append extent. A known length permits concurrent writes to reserved offsets.
    /// An unknown-length writer reserves its block until completion. Interleaved writers use another
    /// block rather than waiting on one another; completed blocks can accept subsequent entries.
    /// </summary>
    public Stream CreateWriteStream(string key, int bufferSize = 1 << 16, long? expectedLength = null,
        CancellationToken cancellationToken = default)
        => CreateWriteStream(key, GetCurrentWriteLane(), bufferSize, expectedLength, cancellationToken);

    /// <summary>
    /// Creates a single-owner contiguous writer in an explicit lane. Only metadata reservations hold
    /// the cache lock; opening/growing files, payload writes, and cleanup happen outside it.
    /// A writer is not a concurrent-write Stream; independent writers and source reads are concurrent.
    /// </summary>
    public Stream CreateWriteStream(string key, CacheWriteLane lane, int bufferSize = 1 << 16,
        long? expectedLength = null, CancellationToken cancellationToken = default)
    {
        ValidateLane(lane);
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(bufferSize);
        if (expectedLength < 0) throw new ArgumentOutOfRangeException(nameof(expectedLength));
        if (expectedLength is { } requested && requested > MaxSingleCacheFileBytes)
            throw new SystemCapacityException(
                $"Cache extent '{key}' requests {requested} bytes; one cache file is limited to {MaxSingleCacheFileBytes} bytes (16 TB).");
        cancellationToken.ThrowIfCancellationRequested();
        Entry entry;
        Block? unusedBlock = null;
        try
        {
            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                cancellationToken.ThrowIfCancellationRequested();
                if (_entries.ContainsKey(key)) throw new InvalidOperationException($"The cache key '{key}' is already registered.");
                var state = _writeLanes[lane.Index];
                var block = state.AppendBlock;
                var reserve = expectedLength ?? 0;
                if (block is null || block.Retired || block.GrowingEntry is not null ||
                    block.End > Options.DiskBlockRolloverSize ||
                    block.End >= MaxSingleCacheFileBytes ||
                    block.End > MaxSingleCacheFileBytes - reserve)
                    block = state.AppendBlock = NewBlock(lane.Index, expectedLength ?? 0);
                try
                {
                    var end = expectedLength is { } length ? checked(block.End + length) : block.End;
                    var liveEntries = checked(block.LiveEntries + 1);
                    if (end > block.End)
                    {
                        // Checked 64-bit arithmetic is the implicit total-cache ceiling.
                        _totalBytes = checked(_totalBytes + (end - block.End));
                    }
                    entry = new Entry(key) { Block = block, Offset = block.End, Writing = true };
                    _entries.Add(key, entry);
                    try { _liveEntries.Add(entry); }
                    catch { _entries.Remove(key); throw; }
                    entry.Tracked = true;
                    block.LiveEntries = liveEntries;
                    block.End = end;
                    if (expectedLength is null) block.GrowingEntry = entry;
                }
                catch { unusedBlock = DetachIfUnused(block); throw; }
            }
        }
        catch { CloseBlock(unusedBlock, suppressErrors: true); throw; }

        var storageReady = false;
        try
        {
            // The first SetLength happens before the primary handle is published. Subsequent
            // reservations grow with a tail write, which cannot truncate another active extent.
            entry.Block!.PrepareExtent(entry.Offset, expectedLength);
            storageReady = true;
            ObjectDisposedException.ThrowIf(_disposed, this);
            cancellationToken.ThrowIfCancellationRequested();
            if (entry.Removed) throw new InvalidOperationException($"Cache key '{key}' was removed while preparing its writer.");
            return new CacheWriteStream(this, entry, bufferSize, expectedLength, cancellationToken);
        }
        catch { Abort(entry, 0, retireBlock: !storageReady); throw; }
    }

    /// <summary>Creates a stable logical key for a session cache entry with a caller-chosen name.</summary>
    public string CreateNamedKey(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ObjectDisposedException.ThrowIf(_disposed, this);
        return $"cache://{SessionId}/named/{Uri.EscapeDataString(name)}";
    }

    /// <summary>Opens an existing committed entry, or returns false when it has not been written yet.</summary>
    public bool TryOpenSource(string key, out IRandomAccessSource? source)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!_entries.TryGetValue(key, out var entry) || !entry.Committed)
            {
                source = null;
                return false;
            }
            source = OpenSourceCore(entry);
            return true;
        }
    }

    /// <summary>
    /// Keeps a committed entry alive after its last reader lease is released. Session caches (audio,
    /// decoded previews) pin entries; the block is deleted with the session, not per preview.
    /// </summary>
    public void Pin(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!_entries.TryGetValue(key, out var entry) || !entry.Committed)
                throw new InvalidOperationException($"Cache key '{key}' is not committed.");
            entry.Pins = checked(entry.Pins + 1);
        }
    }

    /// <summary>Opens another owning lease. A completed writer's pending registration transfers to its first lease.</summary>
    public IRandomAccessSource OpenSource(string key)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!_entries.TryGetValue(key, out var entry))
                throw new FileNotFoundException("Cache entry is missing or not yet committed.", key);
            return OpenSourceCore(entry);
        }
    }

    internal IRandomAccessSource OpenWriteSource(Stream writer)
    {
        var entry = GetWriterEntry(writer);
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!_entries.TryGetValue(entry.Key, out var registered) || !ReferenceEquals(registered, entry))
                throw new FileNotFoundException("Cache writer's entry is no longer registered.", entry.Key);
            return OpenSourceCore(entry);
        }
    }

    private CacheSource OpenSourceCore(Entry entry)
    {
        if (!entry.Committed) throw new FileNotFoundException("Cache entry is not yet committed.", entry.Key);
        var leases = checked(entry.Leases + 1);
        var source = new CacheSource(this, entry);
        entry.Opened = true;
        entry.Leases = leases;
        return source;
    }

    internal void RemoveWriteStream(Stream writer)
    {
        var entry = GetWriterEntry(writer);
        Block? released;
        lock (_gate)
        {
            RemoveRegistration(entry);
            released = TryReleaseEntry(entry);
        }
        CloseBlock(released, suppressErrors: true);
    }

    private Entry GetWriterEntry(Stream writer)
    {
        if (writer is not CacheWriteStream cacheWriter || !cacheWriter.IsOwnedBy(this))
            throw new ArgumentException("The stream is not a writer owned by this cache.", nameof(writer));
        return cacheWriter.Entry;
    }

    /// <summary>Unregisters an entry. Existing owning leases remain readable until disposed.</summary>
    public void Remove(string key)
    {
        Block? released;
        lock (_gate)
        {
            if (!_entries.Remove(key, out var entry)) return;
            entry.Removed = true;
            released = TryReleaseEntry(entry);
        }
        CloseBlock(released);
    }

    public CacheStorageSnapshot Snapshot()
    {
        lock (_gate) return new(_entries.Count, _blocks.Count, 0, _totalBytes,
            _blocks.Select(static block => block.Path).ToArray())
        {
            ReadHandles = _blocks.Sum(static block => block.ReaderHandleCount),
            Files = _files.Count,
        };
    }

    private Block NewBlock(int laneIndex, long initialLength)
    {
        _blockCounter = checked(_blockCounter + 1);
        var path = Path.Combine(SessionDirectory, $"block-{_blockCounter:D6}-lane-{laneIndex:D3}.cache");
        var block = new Block(path, laneIndex, initialLength, Options.ReadStreamCount);
        _blocks.Add(block);
        return block;
    }
    private void ReleaseLease(Entry entry)
    {
        Block? released;
        lock (_gate)
        {
            if (entry.Leases > 0) entry.Leases--;
            if (entry.Leases == 0 && entry.Opened && !entry.Writing && entry.Pins == 0)
            {
                RemoveRegistration(entry);
            }
            released = TryReleaseEntry(entry);
        }
        CloseBlock(released);
    }
    private Block? TryReleaseEntry(Entry entry)
    {
        if (!entry.Removed || entry.Leases != 0 || entry.Writing || entry.Released || entry.Pins != 0) return null;
        entry.Released = true;
        entry.Published = null;
        if (entry.Tracked)
        {
            _liveEntries.Remove(entry);
            if (entry.Block is { } block)
            {
                block.LiveEntries--;
                return _disposed ? null : DetachIfUnused(block);
            }
        }
        return null;
    }
    private void RemoveRegistration(Entry entry)
    {
        // An unregistered key may already have been reused while an old owning lease is still live.
        if (_entries.TryGetValue(entry.Key, out var current) && ReferenceEquals(current, entry)) _entries.Remove(entry.Key);
        entry.Removed = true;
    }
    private Block? DetachIfUnused(Block block)
    {
        if (block.LiveEntries != 0 || block.Detached) return null;
        block.Detached = true;
        _totalBytes = checked(_totalBytes - block.End);
        _blocks.Remove(block);
        var lane = _writeLanes[block.LaneIndex];
        if (ReferenceEquals(block, lane.AppendBlock)) lane.AppendBlock = null;
        return block;
    }

    private void CloseBlock(Block? block, bool suppressErrors = false)
    {
        if (block is null) return;
        block.Dispose();
        if (!Options.DeleteSessionOnExit || !block.OwnsFile) return;
        try { File.Delete(block.Path); }
        catch (IOException) when (suppressErrors) { }
        catch (UnauthorizedAccessException) when (suppressErrors) { }
    }

    private void Commit(Entry entry, long length, CancellationToken cancellationToken)
    {
        Block? released;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            cancellationToken.ThrowIfCancellationRequested();
            var block = entry.Block!;
            var end = Math.Max(block.End, checked(entry.Offset + length));
            if (end > block.End)
            {
                _totalBytes = checked(_totalBytes + (end - block.End));
                block.End = end;
            }
            entry.Length = length;
            if (!entry.Removed)
            {
                // Immutable snapshot published before the entry becomes openable; readers never take _gate.
                entry.Published = new ReadState(block, entry.Offset, length);
                entry.Committed = true;
            }
            entry.Writing = false;
            if (ReferenceEquals(block.GrowingEntry, entry)) block.GrowingEntry = null;
            released = TryReleaseEntry(entry);
        }
        CloseBlock(released);
    }
    private void Abort(Entry entry, long attemptedLength, bool retireBlock = false)
    {
        Block? released;
        lock (_gate)
        {
            var block = entry.Block!;
            var end = Math.Max(block.End, checked(entry.Offset + attemptedLength));
            if (end > block.End)
            {
                _totalBytes = checked(_totalBytes + (end - block.End));
                block.End = end;
            }
            if (retireBlock)
            {
                block.Retired = true;
                var lane = _writeLanes[block.LaneIndex];
                if (ReferenceEquals(lane.AppendBlock, block)) lane.AppendBlock = null;
            }
            if (ReferenceEquals(block.GrowingEntry, entry)) block.GrowingEntry = null;
            entry.Writing = false;
            RemoveRegistration(entry);
            released = TryReleaseEntry(entry);
        }
        CloseBlock(released, suppressErrors: true);
    }
    public void Dispose()
    {
        Block[] blocks;
        TempCacheFile[] files;
        lock (_gate)
        {
            if (_disposed) return;
            files = _files.ToArray();
            _files.Clear();
            // If the CLR cannot allocate this small metadata snapshot, do not half-dispose the
            // cache and strand its live handles behind an already-set disposed flag.
            blocks = _blocks.ToArray();
            _disposed = true;
            RetireReadWindows();
            foreach (var entry in _liveEntries)
            {
                entry.Removed = true;
                entry.Released = true;
                entry.Published = null;
            }
            _entries.Clear(); _liveEntries.Clear(); _totalBytes = 0;
            _blocks.Clear();
            foreach (var lane in _writeLanes) lane.AppendBlock = null;
        }
        foreach (var block in blocks) CloseBlock(block, suppressErrors: true);
        foreach (var file in files) file.Dispose();
        // The marker must be closed before the directory is removed on Windows.
        try { _sessionLock?.Dispose(); } catch (Exception) { }
        // Media decode caches are dropped even when sessions are kept on exit: they exist only to
        // make repeated previews cheap inside one run.
        try { Directory.Delete(Path.Combine(SessionDirectory, "media"), recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        if (Options.DeleteSessionOnExit)
            try { Directory.Delete(SessionDirectory, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private sealed class Entry(string key)
    {
        public string Key { get; } = key;
        public Block? Block;
        public long Offset, Length;
        /// <summary>Immutable read snapshot published on commit. Readers use only this, never _gate.</summary>
        public volatile ReadState? Published;
        public int Leases;
        public int Pins;
        public volatile bool Writing;
        public bool Committed, Opened, Tracked;
        public volatile bool Removed;
        public volatile bool Released;
    }
    private sealed class ReadState(Block block, long offset, long length)
    {
        public Block Block { get; } = block;
        public long Offset { get; } = offset;
        public long Length { get; } = length;
    }
}
