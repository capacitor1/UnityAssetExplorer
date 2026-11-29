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

    /// <summary>
    /// <c>&lt;root&gt;/&lt;root input file name&gt;/&lt;asset name&gt;&lt;ext&gt;</c>. The group is the
    /// original file the user opened (for example <c>settingsui.bundle/</c>), not the inner
    /// SerializedFile node or CAB name.
    /// </summary>
    BySourceFileName = 2,

    /// <summary>
    /// <c>&lt;root&gt;/&lt;asset name&gt;&lt;ext&gt;</c>: no type/container/source subfolders. Name
    /// collisions are still resolved by SHA-256 and deterministic numeric suffixes.
    /// </summary>
    Flat = 3,
}
