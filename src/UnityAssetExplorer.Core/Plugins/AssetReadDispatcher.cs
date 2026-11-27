using UnityAssetExplorer.Core.Session;

namespace UnityAssetExplorer.Core.Plugins;

/// <summary>
/// Dispatch bridge used by the standard typed readers. Call sites keep their current shape;
/// a selected plugin can replace the whole type while session-less tests still use the standard path.
/// </summary>
public static class AssetReadDispatcher
{
    public static T Read<T>(AssetEntry entry, Func<T> standard) where T : class
        => Read(entry, standard, CancellationToken.None);

    public static T Read<T>(AssetEntry entry, Func<T> standard, CancellationToken cancellationToken,
        bool includeModelData = false) where T : class
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(standard);
        if (entry.File.TypePlugins is { } plugins &&
            plugins.TryRead(entry, cancellationToken, out var value, includeModelData))
        {
            // value is non-null by the registry contract; a mismatch here is a plugin bug and must
            // name both the produced and the expected type so the failing plugin is identifiable.
            if (value is not T typed)
            {
                throw new InvalidDataException(
                    $"Type plugin returned {value.GetType()} for {entry.TypeName} (path id {entry.PathId}); expected {typeof(T)}.");
            }

            return typed;
        }
        return standard();
    }
}
