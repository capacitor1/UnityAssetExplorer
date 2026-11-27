namespace UnityAssetExplorer.Core.Assets.GameObject;

/// <summary>Hierarchy build phases in execution order. Units are local to the named phase.</summary>
public enum HierarchyBuildStage
{
    ReadingNodes = 0,
    ResolvingParents = 1,
    ResolvingChildren = 2,
    BreakingCycles = 3,
    Finalizing = 4,
}

/// <summary>
/// One state-only hierarchy build observation. Parallel read workers may publish observations
/// out of order; hosts should use a latest-state mailbox or another thread-safe progress sink.
/// </summary>
public readonly record struct HierarchyBuildProgress(
    HierarchyBuildStage Stage, int Completed, int Total, string? Item = null);
