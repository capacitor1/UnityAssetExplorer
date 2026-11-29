namespace UnityAssetExplorer.Core.Session;

/// <summary>
/// Physical location of one SerializedFile. The source range is the outer container unit; the
/// node path selects the SerializedFile inside that decoded unit.
/// </summary>
public sealed record AssetLocator(
    string SourcePath,
    long SourceOffset,
    long SourceLength,
    string? ContainerPath,
    long NodeOffset,
    long NodeSize);
