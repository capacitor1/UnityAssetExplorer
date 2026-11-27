using UnityAssetExplorer.Core.Session;

namespace UnityAssetExplorer.Core.Plugins;

/// <summary>Everything a type plugin receives. The whole object payload is read by the plugin itself.</summary>
public readonly record struct AssetReadContext(
    AssetEntry Entry, CancellationToken CancellationToken, bool IncludeModelData = false);

/// <summary>
/// A logical plugin that may take over parsing of one or more serialized types. Plugins are
/// compile-time modules selected explicitly by the host; no dynamic assembly loading is used.
/// A plugin receives the original object source through <see cref="AssetEntry.Open"/> and returns
/// the standard typed asset plus any private fields in its extension bag.
/// </summary>
public interface IAssetTypePlugin
{
    string Name { get; }

    /// <summary>
    /// Higher priority wins. Two plugins may share a priority only when they cannot claim the same
    /// object; declare <see cref="ClassIds"/> on both to prove that. The standard Unity plugin uses
    /// <see cref="int.MinValue"/>.
    /// </summary>
    int Priority { get; }

    /// <summary>
    /// The serialized class ids this plugin can ever claim, used only to decide whether a shared
    /// priority is ambiguous. <see langword="null"/> means "not declared", which keeps the strict
    /// rule: a shared priority with an undeclared neighbour is rejected.
    /// </summary>
    IReadOnlyCollection<int>? ClassIds => null;

    /// <summary>
    /// Claims the object. The registry caches the selected plugin per object and <see cref="AssetReadContext.IncludeModelData"/>,
    /// so this method runs once per distinct request and must be side-effect free.
    /// </summary>
    bool CanRead(AssetReadContext context);

    /// <summary>
    /// Returns the standard typed asset. The requested type is validated by the registry.
    /// The registry evaluates <see cref="CanRead"/> once per object and caches the winner, so the
    /// method must be pure with respect to the file and must not return <see langword="null"/>.
    /// </summary>
    object Read(AssetReadContext context);
}
