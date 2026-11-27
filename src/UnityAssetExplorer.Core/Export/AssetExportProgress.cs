using UnityAssetExplorer.Core.Session;

namespace UnityAssetExplorer.Core.Export;

public enum AssetExportStage
{
    Planning,
    Exporting,
}

/// <summary>Item-count progress for an export batch. Never used to reject or truncate work.</summary>
public readonly record struct AssetExportProgress(int Completed, int Total, AssetEntry? Current, string? Message)
{
    /// <summary>Filename planning is metadata-only and completes before publication workers start.</summary>
    public AssetExportStage Stage { get; init; } = AssetExportStage.Exporting;

    /// <summary>Output path of the just-completed item; null while planning or when no path exists.</summary>
    public string? Path { get; init; }

    /// <summary>Cumulative bytes written by completed assets in this batch (duplicates excluded).</summary>
    public long BytesWritten { get; init; }

    /// <summary>Elapsed time since publication workers started; zero while planning.</summary>
    public TimeSpan Elapsed { get; init; }
}
