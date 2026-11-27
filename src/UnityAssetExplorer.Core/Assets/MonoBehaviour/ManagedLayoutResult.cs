using UnityAssetExplorer.Core.Diagnostics;
using UnityAssetExplorer.Core.Formats.TypeTree;

namespace UnityAssetExplorer.Core.Assets.MonoBehaviour;

/// <summary>A cached layout or its original, stable failure reason (including negative results).</summary>
public sealed record ManagedLayoutResult(TypeTree? Layout, string? Error)
{
    internal static ManagedLayoutResult Unavailable(string error)
        => new(null, error);

    internal static ManagedLayoutResult Unsupported(string error)
        => new(null, error);
}
