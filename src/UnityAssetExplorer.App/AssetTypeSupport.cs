using UnityAssetExplorer.Core.Export;
using UnityAssetExplorer.Core.Session;

namespace UnityAssetExplorer.App;

/// <summary>
/// Per-type "can be browsed/exported normally" switch. It is derived from the built-in typed
/// exporters plus the selected game plugin's typed exporters, so a plugin-owned private type
/// (for example GI's MiHoYoBinData) is shown and exported without adding another list.
/// Unknown types remain available only through "Show unsupported asset types" and Raw/Dump.
/// </summary>
internal sealed class AssetTypeSupport
{
    private readonly AssetExporterRegistry _builtIn = BuiltInExporters.CreateRegistry();
    private readonly IReadOnlyList<IAssetExporter> _pluginExporters;

    public AssetTypeSupport(IReadOnlyList<IAssetExporter>? pluginExporters = null)
        => _pluginExporters = pluginExporters ?? [];

    public static AssetTypeSupport Default { get; } = new();

    public bool IsSupported(AssetEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return IsSupported(entry.ClassId);
    }

    public bool IsSupported(int classId)
    {
        if (_builtIn.FindRegistered(classId) is not null) return true;
        foreach (var exporter in _pluginExporters)
            if (exporter.ClassId == classId) return true;
        return false;
    }
}
