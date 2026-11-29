using UnityAssetExplorer.Core.Games.UnityCn.Containers;

namespace UnityAssetExplorer.Core.Games.UnityCn;

/// <summary>
/// Generic Unity China (<c>UnityCN</c>) host composition. A bundle may be a plain UnityFS archive
/// or carry the UnityCN record; the selected 16-byte key is supplied by the host from its own
/// key list. This plugin intentionally has no private asset layout or SerializedFile policy.
/// </summary>
public static class UnityCnPlugin
{
    public const string PluginId = "unity.cn";
    public const string PluginDisplayName = "Unity (CN)";

    /// <summary>
    /// Creates the plugin for one selected key. The app refuses to load files while no key is
    /// selected, so a missing key here is a host programming error rather than a data condition.
    /// </summary>
    public static GamePlugin Create(ReadOnlySpan<byte> key)
    {
        if (key.Length != 16)
        {
            throw new ArgumentException("A UnityCN key must be exactly 16 bytes.", nameof(key));
        }

        return new GamePlugin(PluginId, PluginDisplayName, [new UnityCnBundleHandler(key.ToArray())]);
    }
}
