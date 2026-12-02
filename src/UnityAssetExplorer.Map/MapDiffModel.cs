namespace UnityAssetExplorer.Map;

internal enum MapDiffStatus
{
    Added = 1,
    Removed = 2,
    Changed = 3,
}

internal static class MapDiffStatusText
{
    public static string Get(MapDiffStatus status) => status switch
    {
        MapDiffStatus.Added => MapI18n.T("map.diff.added"),
        MapDiffStatus.Removed => MapI18n.T("map.diff.removed"),
        MapDiffStatus.Changed => MapI18n.T("map.diff.changed"),
        _ => MapI18n.T("map.diff.same"),
    };
}

internal sealed record MapDiffObjectRow(
    MapDiffStatus Status,
    string Name,
    string TypeName,
    string ContainerPath,
    string SourcePath,
    string NodePath,
    long PathId,
    int? OldClassId,
    int? NewClassId,
    string? OldName,
    string? NewName,
    string? OldTypeName,
    string? NewTypeName,
    string? OldContainerPath,
    string? NewContainerPath,
    long? OldSize,
    long? NewSize,
    byte[]? OldHash,
    byte[]? NewHash)
{
    public string StatusText => MapDiffStatusText.Get(Status);
    public string OldHashHex => OldHash is null ? string.Empty : Convert.ToHexString(OldHash);
    public string NewHashHex => NewHash is null ? string.Empty : Convert.ToHexString(NewHash);
}

internal sealed record MapDiffSourceRow(
    MapDiffStatus Status,
    string RelativePath,
    long? OldSize,
    long? NewSize,
    byte[]? OldHash,
    byte[]? NewHash,
    int? OldStatus,
    int? NewStatus)
{
    public string StatusText => MapDiffStatusText.Get(Status);
    public string OldHashHex => OldHash is null ? string.Empty : Convert.ToHexString(OldHash);
    public string NewHashHex => NewHash is null ? string.Empty : Convert.ToHexString(NewHash);
}

internal sealed record MapDiffTypeRow(
    MapDiffStatus Status,
    int ClassId,
    string TypeName,
    int OldCount,
    int NewCount,
    long OldSize,
    long NewSize)
{
    public string StatusText => MapDiffStatusText.Get(Status);
}

internal sealed record MapDiffContainerRow(
    MapDiffStatus Status,
    string Path,
    int OldCount,
    int NewCount,
    long OldSize,
    long NewSize)
{
    public string StatusText => MapDiffStatusText.Get(Status);
}

internal sealed record MapDiffCounts(
    int AddedObjects,
    int RemovedObjects,
    int ChangedObjects,
    int AddedSources,
    int RemovedSources,
    int ChangedSources)
{
    public int ObjectChanges => checked(AddedObjects + RemovedObjects + ChangedObjects);
    public int SourceChanges => checked(AddedSources + RemovedSources + ChangedSources);
}
