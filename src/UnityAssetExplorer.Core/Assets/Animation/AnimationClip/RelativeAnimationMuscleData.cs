using UnityAssetExplorer.Core.IO;

namespace UnityAssetExplorer.Core.Assets.Animation.AnimationClip;

/// <summary>
/// Borrowed source regions of a sized relative muscle structure. Human-pose/default-pose data and
/// opaque alignment regions remain complete; retaining these bytes does not implement humanoid playback.
/// </summary>
public sealed record RelativeAnimationMuscleData(
    long ObjectOffset, uint SerializedSize, IRandomAccessSource SerializedData,
    IRandomAccessSource FixedHeader,
    IRandomAccessSource HumanPose, IRandomAccessSource TransformsAndSpeed,
    IRandomAccessSource IndexArray, IRandomAccessSource ValueDeltas,
    IRandomAccessSource ReferencePose, IRandomAccessSource CurveBlockHeader,
    IReadOnlyList<IRandomAccessSource> OpaqueRegions);
