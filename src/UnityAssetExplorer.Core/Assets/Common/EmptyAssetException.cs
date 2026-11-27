namespace UnityAssetExplorer.Core.Assets.Common;

/// <summary>
/// A well-formed object that simply has nothing to export (an empty mesh, a sprite without a
/// texture, ...). Exporters treat it as "skipped", not as a failure.
/// </summary>
public sealed class EmptyAssetException : Exception
{
    public EmptyAssetException(string message)
        : base(message)
    {
    }

    /// <summary>
    /// Set when the asset deliberately delegates to something outside the file (for example a Font
    /// that references an installed system font by name). Such an asset is not exportable, but it is
    /// not a layout failure either and should never be presented as a bug.
    /// </summary>
    public bool IsExternalReference { get; init; }
}
