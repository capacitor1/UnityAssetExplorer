namespace UnityAssetExplorer.Core.Export;

/// <summary>How output files are grouped on disk.</summary>
public enum ExportLayout
{
    /// <summary>
    /// Flat <c>&lt;root&gt;/&lt;TypeName&gt;/&lt;asset name&gt;&lt;ext&gt;</c>. Works for any asset, even
    /// when the package carries no readable path. Name collisions are resolved by content hash.
    /// </summary>
    ByTypeName = 0,

    /// <summary>
    /// <c>&lt;root&gt;/&lt;container directory&gt;/&lt;asset name&gt;&lt;ext&gt;</c>, using the path declared
    /// by <c>AssetBundle.m_Container</c> (or the bundle node path). Falls back to
    /// <c>&lt;TypeName&gt;/</c> when no readable container exists.
    /// </summary>
    ByContainerPath = 1,
}
