namespace UnityAssetExplorer.Core.Session;

/// <summary>
/// One container unit inside a source file. Map-backed loading passes these ranges to the same
/// container handlers used by a normal session, so a multi-gigabyte concatenated file is never
/// re-expanded as a whole.
/// </summary>
public readonly record struct AssetSourceRange(string SourcePath, long Offset, long Length);
