using System.Collections.Concurrent;
using UnityAssetExplorer.Core.Session;

namespace UnityAssetExplorer.Core.Plugins;

/// <summary>
/// Selects exactly one type plugin per object, in explicit priority order. The standard Unity
/// plugin is the lowest-priority fallback, so a game plugin only states which types it owns.
/// </summary>
public sealed class AssetTypePluginRegistry
{
    private readonly IAssetTypePlugin[] _plugins;

    /// <summary>
    /// Per-file resolution cache. Keyed by <see cref="AssetFile"/> only through a weak reference so
    /// the cache never extends the lifetime of a file that the session has already dropped.
    /// </summary>
    private readonly ConcurrentDictionary<FileKey, ConcurrentDictionary<(long PathId, bool IncludeModelData), IAssetTypePlugin?>> _resolved = [];

    public AssetTypePluginRegistry(IEnumerable<IAssetTypePlugin> plugins)
    {
        ArgumentNullException.ThrowIfNull(plugins);
        var ordered = plugins.Select(static (plugin, index) => (plugin, index)).ToArray();
        if (Array.Exists(ordered, static item => item.plugin is null))
        {
            throw new ArgumentException("A type plugin collection cannot contain null.", nameof(plugins));
        }

        _plugins = ordered
            .OrderByDescending(static item => item.plugin.Priority)
            .ThenBy(static item => item.index)
            .Select(static item => item.plugin)
            .ToArray();

        for (var i = 0; i < _plugins.Length; i++)
        {
            if (string.IsNullOrWhiteSpace(_plugins[i].Name))
            {
                throw new ArgumentException("A type plugin must have a name.", nameof(plugins));
            }

            // A shared priority is only ambiguous when two plugins can claim the same object.
            // Both sides must declare their class ids for us to prove disjointness; an undeclared
            // side keeps the strict "one priority per plugin" rule. Compare every pair in a
            // priority group, not only adjacent entries: A={74}, B={95}, C={74} still makes A/C
            // ambiguous.
            for (var j = 0; j < i; j++)
            {
                if (_plugins[j].Priority != _plugins[i].Priority || !CanOverlap(_plugins[j], _plugins[i]))
                    continue;
                throw new ArgumentException(
                    $"Type plugins '{_plugins[j].Name}' and '{_plugins[i].Name}' share priority {_plugins[i].Priority} " +
                    "and may claim the same type; give one of them a higher priority so selection is explicit.",
                    nameof(plugins));
            }
        }
    }

    public IReadOnlyList<IAssetTypePlugin> Plugins => _plugins;

    /// <summary>
    /// True unless both plugins declare class-id sets that are provably disjoint. A null set means
    /// the plugin did not state its scope, so the shared priority stays ambiguous.
    /// </summary>
    private static bool CanOverlap(IAssetTypePlugin left, IAssetTypePlugin right)
    {
        var leftIds = left.ClassIds;
        var rightIds = right.ClassIds;
        if (leftIds is null || rightIds is null) return true;
        if (leftIds.Count == 0 || rightIds.Count == 0) return true;

        // The declared sets are tiny, so a linear probe avoids allocating a hash set per check.
        foreach (var id in leftIds)
        {
            foreach (var other in rightIds)
            {
                if (id == other) return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Resolves and reads the object. Returns false only when no plugin claims the type, which
    /// lets session-less callers keep using the standard reader directly.
    /// </summary>
    public bool TryRead(AssetEntry entry, CancellationToken cancellationToken, out object value,
        bool includeModelData = false)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (_plugins.Length == 0)
        {
            value = null!;
            return false;
        }
        var perFile = _resolved.GetOrAdd(
            new FileKey(entry.File),
            static (_, plugins) => new ConcurrentDictionary<(long PathId, bool IncludeModelData), IAssetTypePlugin?>(),
            _plugins);
        var key = (entry.PathId, includeModelData);
        if (!perFile.TryGetValue(key, out var plugin))
        {
            plugin = Resolve(entry, includeModelData, cancellationToken);
            // Cache only positive results. A null result has no useful payload and would otherwise
            // grow one entry per read object; the empty per-file table itself is bounded by files.
            if (plugin is not null) perFile.TryAdd(key, plugin);
        }
        if (plugin is null)
        {
            value = null!;
            return false;
        }

        value = plugin.Read(new AssetReadContext(entry, cancellationToken, includeModelData))
            ?? throw new InvalidDataException($"Type plugin '{plugin.Name}' returned null for {entry.TypeName}.");
        return true;
    }

    private IAssetTypePlugin? Resolve(AssetEntry entry, bool includeModelData, CancellationToken cancellationToken)
    {
        // CanRead sees the same token/flags as the read that triggered it; the resolved plugin is
        // cached per (file, path id, include-model-data) so a later call with other flags re-resolves.
        var context = new AssetReadContext(entry, cancellationToken, includeModelData);
        foreach (var plugin in _plugins)
        {
            if (plugin.CanRead(context)) return plugin;
        }
        return null;
    }

    /// <summary>
    /// Identity-only key over a weakly held file, so the registry does not keep a dropped session
    /// file alive just because one of its objects was read.
    /// </summary>
    private readonly struct FileKey(AssetFile file) : IEquatable<FileKey>
    {
        private readonly WeakReference<AssetFile> _file = new(file);

        public bool Equals(FileKey other) =>
            ReferenceEquals(_file, other._file) ||
            (_file.TryGetTarget(out var left) && other._file.TryGetTarget(out var right) && ReferenceEquals(left, right));

        public override bool Equals(object? obj) => obj is FileKey other && Equals(other);

        public override int GetHashCode() => _file.TryGetTarget(out var file) ? file.GetHashCode() : 0;
    }
}
