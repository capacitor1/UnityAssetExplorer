using UnityAssetExplorer.Core.IO;

namespace UnityAssetExplorer.Core.Assets.Animation.AnimationClip;

/// <summary>A serialized external database-bulk reference. Sources are borrowed from the declaring asset file.</summary>
public sealed record AnimationClipStreamingData(long Offset, uint Size, string Path)
{
    public IRandomAccessSource? Source { get; init; }
}
