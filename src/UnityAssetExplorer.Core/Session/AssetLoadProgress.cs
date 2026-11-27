namespace UnityAssetExplorer.Core.Session;

/// <summary>
/// Observable load phases in pipeline order. Units are local to a phase, never a byte estimate
/// or a product of root-file counts and stages. Hosts report the final two UI preparation phases.
/// </summary>
public enum AssetLoadStage
{
    Opening = 0,
    BuildingCatalog = 1,
    ResolvingDependencies = 2,
    MappingContainers = 3,
    EnrichingCatalog = 4,
    ReadingAssetNames = 5,
    PreparingAssetList = 6,
}

/// <summary>
/// One state-only observation. Item identifies a started or completed work item. Completed/Total
/// use the same unit within a named phase; a new enrichment capability can begin another phase.
/// </summary>
public readonly record struct AssetLoadProgress(AssetLoadStage Stage, int Completed, int Total, string? Item = null)
{
    /// <summary>Explicit capability or subphase name; no GUI text or synchronization context.</summary>
    public string? PhaseName { get; init; }

    /// <summary>Strictly increasing for Core observations emitted by one session, including parallel workers.</summary>
    public long Sequence { get; init; }
}
