namespace UnityAssetExplorer.Core.Export;

/// <summary>Independent export paths available for every serialized asset.</summary>
public enum ExportMode
{
    /// <summary>Use the asset's normal exporter; unknown types retain their serialized bytes.</summary>
    Export,

    /// <summary>Copy the entire serialized object unchanged as .dat, without loading dependencies.</summary>
    Raw,

    /// <summary>
    /// Structured dump: objects with a TypeTree stream the same fields as Preview/Dump to .json;
    /// objects without one fall back to the complete raw slice as .dat (identical to Raw).
    /// </summary>
    Dump,
}
