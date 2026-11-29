using UnityAssetExplorer.Core.IO;

namespace UnityAssetExplorer.Core.Assets.Animation.AnimatorController;

/// <summary>Physical field-presence facts; a plugin selects them without changing the Unity version.</summary>
public static class AnimatorControllerLayoutHints
{
    public const string HasBlendTreeTriangles = "animatorController.hasBlendTreeTriangles";
    public const string HasBehaviourVectorDescription = "animatorController.hasStateMachineBehaviourVectorDescription";
    public const string HasStateMachineBehaviours = "animatorController.hasStateMachineBehaviours";
    public const string HasMultiThreadedStateMachine = "animatorController.hasMultiThreadedStateMachine";
    /// <summary>A 16-byte null-PPtr/one-int trailer follows the clip table.</summary>
    public const string HasTailTrailer = "animatorController.hasTailTrailer";
    /// <summary>Two floats, four Int32 fields and two booleans are interleaved into each transition.</summary>
    public const string HasTransitionAutoOffset = "animatorController.hasTransitionAutoOffset";
    /// <summary>A UInt32 <c>m_TypeID</c> is serialized in each value constant on a 5.5+ stream.</summary>
    public const string HasValueConstantTypeId = "animatorController.hasValueConstantTypeId";
    /// <summary>Preserve bytes after the clip table as an opaque, uninterpreted trailer.</summary>
    public const string PreserveOpaqueTail = "animatorController.preserveOpaqueTail";
}

/// <summary>Explicit layout override for inspection/tests; null retains TypeTree/plugin/standard facts.</summary>
public sealed record AnimatorControllerReadOptions
{
    public bool? HasBlendTreeTriangles { get; init; }
    public bool? HasBehaviourVectorDescription { get; init; }
    public bool? HasStateMachineBehaviours { get; init; }
    public bool? HasMultiThreadedStateMachine { get; init; }
    public bool? HasTailTrailer { get; init; }
}

/// <summary>
/// Borrowed physical triangle table from one BlendTreeNodeConstant. Each element is three Int32
/// vertex indices followed by three 28-byte edge records. Runtime triangulation is not reconstructed.
/// </summary>
public sealed record ControllerBlendTreeTriangleTable(long CountOffset, int Count, IRandomAccessSource Data);
