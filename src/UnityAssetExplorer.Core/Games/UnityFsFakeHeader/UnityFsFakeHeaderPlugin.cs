using UnityAssetExplorer.Core.Games.UnityFsFakeHeader.Containers;

namespace UnityAssetExplorer.Core.Games.UnityFsFakeHeader;

/// <summary>
/// Explicit plugin for UnityFS archives that carry a private prefix in front of the bundle. The
/// first <c>UnityFS</c> signature in the input marks the start of a standard bundle; the skipped
/// prefix is never interpreted, and no compression, encryption or asset layout is changed.
/// </summary>
public static class UnityFsFakeHeaderPlugin
{
    public const string PluginId = "unity.fsfakeheader";
    public const string PluginDisplayName = "Unity (FS Fake Header)";

    public static GamePlugin Instance { get; } =
        new(PluginId, PluginDisplayName, [new UnityFsFakeHeaderContainerHandler()]);
}
