using System.Collections.Frozen;

namespace UnityAssetExplorer.Core.Assets.Common;

/// <summary>Immutable, explicitly selected layout facts. Asset readers never need a game identity.</summary>
public sealed class AssetHints
{
    private static readonly FrozenDictionary<string, bool> EmptyFlags =
        FrozenDictionary<string, bool>.Empty;

    private static readonly FrozenDictionary<string, int> EmptyIntegers =
        FrozenDictionary<string, int>.Empty;

    private readonly FrozenDictionary<string, bool> _flags;
    private readonly FrozenDictionary<string, int> _integers;

    public static AssetHints Empty { get; } = new();

    public AssetHints(IReadOnlyDictionary<string, bool>? flags = null, IReadOnlyDictionary<string, int>? integers = null)
    {
        // Reuse the shared empty frozen tables so the common no-hint case allocates nothing extra.
        _flags = flags is null or { Count: 0 } ? EmptyFlags : flags.ToFrozenDictionary(StringComparer.Ordinal);
        _integers = integers is null or { Count: 0 } ? EmptyIntegers : integers.ToFrozenDictionary(StringComparer.Ordinal);
    }

    private AssetHints(FrozenDictionary<string, bool> flags, FrozenDictionary<string, int> integers)
    {
        _flags = flags;
        _integers = integers;
    }

    public bool GetBool(string key, bool fallback = false) => _flags.GetValueOrDefault(key, fallback);
    public int GetInt(string key, int fallback = 0) => _integers.GetValueOrDefault(key, fallback);
    public bool? FindBool(string key) => _flags.TryGetValue(key, out var value) ? value : null;
    public int? FindInt(string key) => _integers.TryGetValue(key, out var value) ? value : null;

    /// <summary>Returns an immutable explicit overlay; unspecified layout facts retain their values.</summary>
    public AssetHints With(IReadOnlyDictionary<string, bool>? flags = null,
        IReadOnlyDictionary<string, int>? integers = null)
    {
        var hasFlags = flags is { Count: > 0 };
        var hasIntegers = integers is { Count: > 0 };
        if (!hasFlags && !hasIntegers) return this;

        // Only the overlaid table is copied; the untouched table is shared with this instance.
        FrozenDictionary<string, bool> mergedFlags;
        if (hasFlags)
        {
            var map = new Dictionary<string, bool>(_flags.Count + flags!.Count, StringComparer.Ordinal);
            foreach (var pair in _flags) map[pair.Key] = pair.Value;
            foreach (var pair in flags) map[pair.Key] = pair.Value;
            mergedFlags = map.ToFrozenDictionary(StringComparer.Ordinal);
        }
        else
        {
            mergedFlags = _flags;
        }

        FrozenDictionary<string, int> mergedIntegers;
        if (hasIntegers)
        {
            var map = new Dictionary<string, int>(_integers.Count + integers!.Count, StringComparer.Ordinal);
            foreach (var pair in _integers) map[pair.Key] = pair.Value;
            foreach (var pair in integers) map[pair.Key] = pair.Value;
            mergedIntegers = map.ToFrozenDictionary(StringComparer.Ordinal);
        }
        else
        {
            mergedIntegers = _integers;
        }

        return new(mergedFlags, mergedIntegers);
    }
}
