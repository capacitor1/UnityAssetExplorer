namespace UnityAssetExplorer.Core.Export;

/// <summary>A possible output file, or an entire auxiliary output directory, for one export request.</summary>
public readonly record struct ExportPathClaim(string Path, bool IsDirectory = false);
