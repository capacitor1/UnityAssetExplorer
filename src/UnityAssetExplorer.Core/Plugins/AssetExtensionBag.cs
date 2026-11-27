namespace UnityAssetExplorer.Core.Plugins;

/// <summary>
/// A string-keyed bag for fields owned by a game plugin. Core consumers never inspect it; a
/// plugin or a private type can read a private field such as <c>m_ACLData</c> without Core
/// learning the field or the game. Standard typed fields stay strongly typed.
/// Writes are atomic per key, so a plugin may publish values while readers on other threads read
/// them, and <see cref="Values"/> returns a consistent snapshot the caller may keep.
/// </summary>
public sealed class AssetExtensionBag
{
    private readonly Dictionary<string, object?> _values = new(StringComparer.Ordinal);
    private readonly Lock _gate = new();

    public IReadOnlyDictionary<string, object?> Values
    {
        get
        {
            lock (_gate)
            {
                return new Dictionary<string, object?>(_values, StringComparer.Ordinal);
            }
        }
    }

    public bool TryGet<T>(string key, out T value)
    {
        object? raw;
        lock (_gate)
        {
            _values.TryGetValue(key, out raw);
        }

        if (raw is T typed)
        {
            value = typed;
            return true;
        }

        value = default!;
        return false;
    }

    public object? this[string key]
    {
        get
        {
            lock (_gate)
            {
                return _values.GetValueOrDefault(key);
            }
        }
        set
        {
            ArgumentNullException.ThrowIfNull(key);
            lock (_gate)
            {
                _values[key] = value;
            }
        }
    }
}
