using UnityAssetExplorer.Core.Session;

namespace UnityAssetExplorer.Map;

internal sealed record MapBuildOptions(
    string PluginId,
    string PluginDisplayName,
    string RootPath,
    string OutputPath,
    byte[]? UnityCnKey = null,
    string? BaseMapPath = null);

internal static class MapSourceStatus
{
    public const int Indexed = 0;
    public const int Empty = 1;
    public const int Failed = 2;
}

internal sealed record MapBuildProgress(
    string Stage, int Completed, int Total, string? Current = null);

internal sealed record MapObjectRow(
    long Id,
    long FileId,
    long PathId,
    int ClassId,
    string TypeName,
    string Name,
    string? ContainerPath,
    long DataOffset,
    long DataSize,
    byte[] Hash,
    bool Exportable,
    long SourceId,
    string SourcePath,
    long SourceOffset,
    long SourceLength,
    string? NodePath,
    long NodeOffset,
    long NodeSize)
{
    public string SourceFileName => Path.GetFileName(SourcePath);
    public string HashHex => Convert.ToHexString(Hash);
    public string DisplayName => string.IsNullOrEmpty(Name) ? $"#{PathId}" : Name;
}

internal sealed record MapSourceRow(
    long Id, string RelativePath, long Size, long MTimeUtcTicks, byte[] Hash, int Status, string? Error);

internal sealed record MapContainerRow(long Id, string Path, int ObjectCount, long TotalSize);

internal sealed record MapTypeRow(int ClassId, string TypeName, int ObjectCount, long TotalSize);

internal sealed record MapReferenceRow(
    string Relation,
    int Ordinal,
    long TargetObjectId,
    string TargetName,
    string TargetType,
    string? TargetContainer,
    long TargetPathId,
    bool Resolved);

internal sealed record MapInfo(
    int FormatVersion,
    string PluginId,
    string PluginName,
    string CreatedUtc,
    bool Complete,
    string RootPath,
    int SourceCount,
    int UnitCount,
    int FileCount,
    int ObjectCount,
    int ReferenceCount,
    int ErrorCount,
    int WarningCount,
    long TotalSourceBytes,
    long TotalObjectBytes,
    string HashAlgorithm);

internal sealed class MapOpenResult(MapInfo info, IReadOnlyList<MapSourceRow> sources,
    IReadOnlyList<MapTypeRow> types)
{
    public MapInfo Info { get; } = info;
    public IReadOnlyList<MapSourceRow> Sources { get; } = sources;
    public IReadOnlyList<MapTypeRow> Types { get; } = types;
}

internal sealed record MapObjectFilter(
    string? Name,
    int? ClassId,
    long? SourceId,
    string? ContainerPrefix,
    int SortColumn,
    bool SortDescending)
{
    public bool OrphansOnly { get; init; }
    public bool DuplicatesOnly { get; init; }
}
