using UnityAssetExplorer.Core.Session;

namespace UnityAssetExplorer.Core.Export;

public enum ExportStatus
{
    Written = 0,
    Duplicate = 1,
    Skipped = 2,
    Failed = 3,
}

/// <summary>Result of exporting one catalog entry.</summary>
public sealed record ExportResult(AssetEntry Entry, ExportStatus Status, string? Path, long Bytes, string? Message)
{
    public static ExportResult FromWrite(AssetEntry entry, ExportWriteResult write)
        => new(
            entry,
            write.Status == ExportWriteStatus.Written ? ExportStatus.Written : ExportStatus.Duplicate,
            write.Path,
            write.Bytes,
            null);

    public static ExportResult Skip(AssetEntry entry, string message)
        => new(entry, ExportStatus.Skipped, null, 0, message);

    public static ExportResult Fail(AssetEntry entry, string message)
        => new(entry, ExportStatus.Failed, null, 0, message);
}

/// <summary>Deterministic, ordered outcome of one export run.</summary>
public sealed record ExportSummary(
    int Total,
    int Written,
    int Duplicates,
    int Skipped,
    int Failed,
    IReadOnlyList<ExportResult> Results)
{
    public static ExportSummary Create(IReadOnlyList<ExportResult> results)
    {
        ArgumentNullException.ThrowIfNull(results);

        var written = 0;
        var duplicates = 0;
        var skipped = 0;
        var failed = 0;
        foreach (var result in results)
        {
            switch (result.Status)
            {
                case ExportStatus.Written:
                    written++;
                    break;
                case ExportStatus.Duplicate:
                    duplicates++;
                    break;
                case ExportStatus.Skipped:
                    skipped++;
                    break;
                case ExportStatus.Failed:
                    failed++;
                    break;
            }
        }

        return new ExportSummary(results.Count, written, duplicates, skipped, failed, results);
    }
}
