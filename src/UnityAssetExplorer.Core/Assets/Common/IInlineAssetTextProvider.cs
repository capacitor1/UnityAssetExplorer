using UnityAssetExplorer.Core.Session;

namespace UnityAssetExplorer.Core.Assets.Common;

/// <summary>
/// Explicit game capability: reads a named text slot from a MonoBehaviour payload when the
/// standard Unity reference does not carry it. Core consumers ask for a semantic slot
/// (for example <c>spine.atlasText</c>) and never contain a game identity or layout.
/// </summary>
public interface IInlineAssetTextProvider
{
    string Name { get; }

    bool TryRead(AssetEntry entry, string scriptFullName, string slot, out InlineAssetText value,
        CancellationToken cancellationToken = default);
}

/// <summary>Inline text plus the material references that belong to the same named layout.</summary>
public sealed record InlineAssetText(string Text, IReadOnlyList<PPtr> MaterialReferences);
