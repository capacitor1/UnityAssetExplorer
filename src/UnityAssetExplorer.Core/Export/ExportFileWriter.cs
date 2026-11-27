using System.Buffers;
using System.Collections.Concurrent;
using System.Globalization;
using System.Numerics;
using System.Security.Cryptography;
using UnityAssetExplorer.Core.IO;

namespace UnityAssetExplorer.Core.Export;

public enum ExportWriteStatus
{
    Written = 0,
    Duplicate = 1,
}

/// <summary>Outcome of one file write. <see cref="Path"/> is the file actually written or matched.</summary>
public sealed record ExportWriteResult(string Path, ExportWriteStatus Status, long Bytes);

/// <summary>
/// Writes exported files with content-addressed collision handling:
/// <list type="bullet">
/// <item>content is written to a temporary file in the target directory first;</item>
/// <item>if the target name is free, the temporary file is moved into place;</item>
/// <item>if it exists, the existing file's SHA-256 is compared: identical content is skipped,
/// different content gets <c>name (0)</c>, <c>name (1)</c>, ... like AnimeStudio.</item>
/// </list>
/// Hashing the already exported file (not the package payload) makes repeated runs idempotent.
/// Per-writer fingerprints and suffix cursors avoid re-reading every earlier collision on each
/// write. Fingerprints are never reused across batches and matched files are checked for changes.
/// </summary>
public sealed class ExportFileWriter
{
    private readonly ConcurrentDictionary<string, CollisionFamily> _families = new(StringComparer.OrdinalIgnoreCase);

    public ExportFileWriter(string rootDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootDirectory);

        RootDirectory = Path.GetFullPath(rootDirectory);
        Directory.CreateDirectory(RootDirectory);
    }

    public string RootDirectory { get; }

    public ExportWriteResult Write(string targetPath, Action<string> writeContent,
        CancellationToken cancellationToken = default)
        => Write(targetPath, writeContent, beforeCommit: null, cancellationToken);

    internal ExportWriteResult Write(string targetPath, Action<string> writeContent, Action? beforeCommit,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetPath);
        ArgumentNullException.ThrowIfNull(writeContent);
        cancellationToken.ThrowIfCancellationRequested();

        var fullPath = Path.GetFullPath(targetPath);
        if (!IsUnderRoot(fullPath))
        {
            throw new InvalidDataException($"Export path '{fullPath}' escapes '{RootDirectory}'.");
        }
        if (string.Equals(fullPath, RootDirectory, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("An exported file must be below the output directory, not the directory itself.");

        var directory = Path.GetDirectoryName(fullPath)
            ?? throw new InvalidDataException($"Export path '{fullPath}' has no directory.");
        Directory.CreateDirectory(directory);

        // Unique per write, not just per writer instance: independent exporters (and repeated
        // batches) may target the same directory concurrently in one process.
        var tempPath = Path.Combine(directory,
            $".uae-{Environment.ProcessId}-{Guid.NewGuid():N}.tmp");

        try
        {
            writeContent(tempPath);

            var hash = HashFile(tempPath, cancellationToken);
            var bytes = hash.Bytes;

            beforeCommit?.Invoke();

            var family = _families.GetOrAdd(ExportPathPolicy.CollisionKey(fullPath), static _ => new CollisionFamily());
            lock (family.Gate)
            {
                if (!family.Targets.TryGetValue(fullPath, out var target))
                    family.Targets.Add(fullPath, target = new TargetState());
                if (target.ByContent.TryGetValue(hash, out var match))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (match.IsCurrent())
                        return new ExportWriteResult(match.Path, ExportWriteStatus.Duplicate, bytes);
                    // A modified/deleted matched file is not a duplicate. Rebuild this name's
                    // candidate sequence rather than trusting an old digest or overwriting it.
                    target.Reset();
                }

                for (; ; target.NextAttempt++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var candidate = target.NextAttempt < 0 ? fullPath : AddSuffix(fullPath, target.NextAttempt);

                    // A non-file entry (directory) occupies this name; remember it so later
                    // requests do not re-probe the same slot on every write, then move on.
                    if (Directory.Exists(candidate))
                    {
                        target.OccupiedByDirectory.Add(candidate);
                        continue;
                    }
                    if (target.OccupiedByDirectory.Contains(candidate))
                    {
                        continue;
                    }

                    // A single existence-independent move: File.Move throws if the destination
                    // already exists, so the check/move race collapses into one atomic attempt.
                    var moved = false;
                    try
                    {
                        File.Move(tempPath, candidate);
                        moved = true;
                    }
                    catch (IOException) when (Directory.Exists(candidate))
                    {
                        // A directory appeared between our check and the move; try the next suffix.
                        target.OccupiedByDirectory.Add(candidate);
                        continue;
                    }
                    catch (IOException)
                    {
                        // Another writer committed this name between our check and the move:
                        // fall through and compare its bytes so identical content stays a
                        // duplicate instead of becoming a numbered copy.
                        if (!File.Exists(candidate))
                        {
                            throw;
                        }
                    }

                    if (moved)
                    {
                        var fingerprint = CachedFile.FromKnownContent(candidate, hash);
                        family.Files[candidate] = fingerprint;
                        target.ByContent.TryAdd(hash, fingerprint);
                        target.NextAttempt++;
                        return new ExportWriteResult(candidate, ExportWriteStatus.Written, bytes);
                    }

                    if (!family.Files.TryGetValue(candidate, out var existing) || !existing.IsCurrent())
                    {
                        existing = CachedFile.Read(candidate, cancellationToken);
                        family.Files[candidate] = existing;
                    }
                    target.ByContent.TryAdd(existing.Content, existing);
                    if (existing.Content == hash)
                    {
                        target.NextAttempt++;
                        return new ExportWriteResult(candidate, ExportWriteStatus.Duplicate, bytes);
                    }
                }

            }
        }
        finally
        {
            TryDelete(tempPath);
        }
    }

    private bool IsUnderRoot(string fullPath)
    {
        var prefix = RootDirectory.EndsWith(Path.DirectorySeparatorChar)
            ? RootDirectory
            : RootDirectory + Path.DirectorySeparatorChar;
        return fullPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ||
               string.Equals(fullPath, RootDirectory, StringComparison.OrdinalIgnoreCase);
    }

    private static string AddSuffix(string path, BigInteger index)
    {
        var directory = Path.GetDirectoryName(path) ?? string.Empty;
        var stem = Path.GetFileNameWithoutExtension(path);
        var extension = Path.GetExtension(path);
        var name = $"{stem} ({index.ToString(CultureInfo.InvariantCulture)}){extension}";
        return directory.Length == 0 ? name : Path.Combine(directory, name);
    }

    private static ContentHash HashFile(string path, CancellationToken cancellationToken)
    {
        using var source = FileSource.Open(path);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = ArrayPool<byte>.Shared.Rent(1 << 16);
        try
        {
            for (long offset = 0; offset < source.Length;)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var count = (int)Math.Min(buffer.Length, source.Length - offset);
                source.ReadExactly(offset, buffer.AsSpan(0, count));
                hash.AppendData(buffer, 0, count);
                offset += count;
            }
            cancellationToken.ThrowIfCancellationRequested();
            return new(source.Length, Convert.ToHexString(hash.GetHashAndReset()));
        }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
    }

    private readonly record struct ContentHash(long Bytes, string Sha256);

    private sealed record CachedFile(string Path, ContentHash Content, long WrittenTicks)
    {
        public static CachedFile Read(string path, CancellationToken cancellationToken)
        {
            var before = new FileInfo(path);
            var bytes = before.Length;
            var written = before.LastWriteTimeUtc.Ticks;
            var result = FromKnownContent(path, HashFile(path, cancellationToken));
            if (result.Content.Bytes != bytes || result.WrittenTicks != written)
                throw new IOException($"Export file '{path}' changed while its content was being hashed.");
            return result;
        }

        public static CachedFile FromKnownContent(string path, ContentHash content)
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length != content.Bytes)
                throw new IOException($"Export file '{path}' changed while its content was being hashed or committed.");
            return new(path, content, info.LastWriteTimeUtc.Ticks);
        }

        public bool IsCurrent()
        {
            var info = new FileInfo(Path);
            return info.Exists && info.Length == Content.Bytes &&
                info.LastWriteTimeUtc.Ticks == WrittenTicks;
        }
    }

    private sealed class CollisionFamily
    {
        public Lock Gate { get; } = new();
        public Dictionary<string, TargetState> Targets { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, CachedFile> Files { get; } = new(StringComparer.OrdinalIgnoreCase);
    }

    private sealed class TargetState
    {
        public BigInteger NextAttempt = -1;
        public Dictionary<ContentHash, CachedFile> ByContent { get; } = [];
        // Names permanently occupied by a directory in this writer; skipped without re-probing.
        public HashSet<string> OccupiedByDirectory { get; } = new(StringComparer.OrdinalIgnoreCase);

        public void Reset()
        {
            NextAttempt = -1;
            ByContent.Clear();
            OccupiedByDirectory.Clear();
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
