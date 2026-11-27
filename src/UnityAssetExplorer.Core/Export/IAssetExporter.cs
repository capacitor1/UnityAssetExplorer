using UnityAssetExplorer.Core.Session;

namespace UnityAssetExplorer.Core.Export;

/// <summary>
/// One asset type's exporter. Implementations live next to their asset type
/// (<c>Assets/&lt;Type&gt;/&lt;Type&gt;Exporter.cs</c>) and must not know about the UI.
/// </summary>
public interface IAssetExporter
{
    /// <summary>Unity class id this exporter handles (see <c>ClassId</c>).</summary>
    int ClassId { get; }

    /// <summary>Type folder name used by <see cref="ExportLayout.ByTypeName"/>.</summary>
    string TypeName { get; }

    /// <summary>
    /// Exports one object. Throwing is allowed: the session records the failure as a diagnostic
    /// and keeps going. Return <see cref="ExportResult.Skip"/> for "nothing to export".
    /// </summary>
    ExportResult Export(AssetExportContext context, AssetEntry entry);
}

/// <summary>Class-id to exporter mapping. Registering a type twice replaces the old exporter.</summary>
public sealed class AssetExporterRegistry
{
    private readonly Dictionary<int, IAssetExporter> _byClass = [];
    private readonly IAssetExporter _raw = new RawAssetExporter();
    private readonly IAssetExporter _dump = new DumpAssetExporter();
    private readonly IReadOnlyList<ExportMode> _modes =
        Array.AsReadOnly(new[] { ExportMode.Export, ExportMode.Raw, ExportMode.Dump });

    public IReadOnlyCollection<IAssetExporter> Exporters => _byClass.Values;

    /// <summary>These paths exist for every asset, including unknown types and broken typed payloads.</summary>
    public IReadOnlyList<ExportMode> Modes => _modes;

    public void Register(IAssetExporter exporter)
    {
        ArgumentNullException.ThrowIfNull(exporter);
        _byClass[exporter.ClassId] = exporter;
    }

    /// <summary>
    /// Raw and Dump bypass typed registration; normal Export uses raw for an unknown class.
    /// </summary>
    public IAssetExporter Find(int classId, ExportMode mode = ExportMode.Export) => mode switch
    {
        ExportMode.Export => _byClass.GetValueOrDefault(classId) ?? _raw,
        ExportMode.Raw => _raw,
        ExportMode.Dump => _dump,
        _ => throw new ArgumentOutOfRangeException(nameof(mode), mode, "Unknown export mode."),
    };

    /// <summary>Returns only an explicitly registered normal exporter, without generic raw fallback.</summary>
    public IAssetExporter? FindRegistered(int classId) => _byClass.GetValueOrDefault(classId);

    public static AssetExporterRegistry CreateDefault() => BuiltInExporters.CreateRegistry();
}
