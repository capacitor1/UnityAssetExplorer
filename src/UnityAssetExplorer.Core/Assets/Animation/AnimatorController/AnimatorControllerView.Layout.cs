using UnityAssetExplorer.Core.Assets.Common;
using UnityAssetExplorer.Core.Session;

namespace UnityAssetExplorer.Core.Assets.Animation.AnimatorController;

public sealed partial class AnimatorControllerView
{
    private readonly record struct ControllerLayout(bool EvaluateTransitionsOnStart, bool StateEvaluateTransitionsOnStart,
        int EntityStride, bool BehaviourDescription, bool Behaviours, bool MultiThreaded, bool BlendTreeTriangles,
        bool TailTrailer, bool TransitionAutoOffset = false, bool ValueConstantTypeId = false,
        bool PreserveOpaqueTail = false);

    private static ControllerLayout LayoutFor(UnityVersion version)
        => new(version.AtLeast(6000, 5), version.AtLeast(6000, 5), version.AtLeast(6000, 5) ? 8 : version.AtLeast(6000, 2) ? 4 : 0,
            version.AtLeast(6000, 5), version.AtLeast(6000, 5), version.AtLeast(6000, 5), false, false);

    private static ControllerLayout LayoutFor(AssetEntry entry, UnityVersion version)
    {
        if (!entry.HasTypeTree)
        {
            var standard = LayoutFor(version);
            return standard with
            {
                BlendTreeTriangles = entry.Hints.GetBool(AnimatorControllerLayoutHints.HasBlendTreeTriangles),
                BehaviourDescription = entry.Hints.FindBool(AnimatorControllerLayoutHints.HasBehaviourVectorDescription) ?? standard.BehaviourDescription,
                Behaviours = entry.Hints.FindBool(AnimatorControllerLayoutHints.HasStateMachineBehaviours) ?? standard.Behaviours,
                MultiThreaded = entry.Hints.FindBool(AnimatorControllerLayoutHints.HasMultiThreadedStateMachine) ?? standard.MultiThreaded,
                TailTrailer = entry.Hints.GetBool(AnimatorControllerLayoutHints.HasTailTrailer),
                TransitionAutoOffset = entry.Hints.GetBool(AnimatorControllerLayoutHints.HasTransitionAutoOffset),
                ValueConstantTypeId = entry.Hints.GetBool(AnimatorControllerLayoutHints.HasValueConstantTypeId),
                PreserveOpaqueTail = entry.Hints.GetBool(AnimatorControllerLayoutHints.PreserveOpaqueTail),
            };
        }
        var entityStride = 0;
        var tree = entry.File.Index.Types[entry.Info.TypeId].Type!;
        for (var i = 0; i < tree.Nodes.Count; i++)
        {
            if (tree.Nodes[i].Name != "m_EntityIdValues") continue;
            // Verify each intermediate node instead of trusting a fixed +3 offset: the serialized
            // shape is m_EntityIdValues -> Array -> (size, data), with data holding the stride.
            if (i + 2 >= tree.Nodes.Count ||
                tree.Nodes[i + 1].Name != "Array" ||
                tree.Nodes[i + 2].Name is not ("size" or "data"))
                throw new NotSupportedException("AnimatorController entity-value array layout is not supported.");
            var dataIndex = tree.Nodes[i + 2].Name == "data" ? i + 2 : i + 3;
            if (dataIndex >= tree.Nodes.Count || tree.Nodes[dataIndex].Name != "data" ||
                tree.Nodes[dataIndex].ByteSize is not (4 or 8))
                throw new NotSupportedException("AnimatorController entity-value element layout is not supported.");
            entityStride = tree.Nodes[dataIndex].ByteSize;
            break;
        }
        // The flag occurs both on the object and on each StateMachineConstant. Global name
        // presence cannot decide which of these two independently serialized slots exists.
        return new(HasDirectField("AnimatorController", "m_EvaluateTransitionsOnStart"),
            HasDirectField("StateMachineConstant", "m_EvaluateTransitionsOnStart"), entityStride,
            entry.Hints.FindBool(AnimatorControllerLayoutHints.HasBehaviourVectorDescription) ?? entry.HasTypeField("m_StateMachineBehaviourVectorDescription"),
            entry.Hints.FindBool(AnimatorControllerLayoutHints.HasStateMachineBehaviours) ?? entry.HasTypeField("m_StateMachineBehaviours"),
            entry.Hints.FindBool(AnimatorControllerLayoutHints.HasMultiThreadedStateMachine) ?? entry.HasTypeField("m_MultiThreadedStateMachine"),
            entry.Hints.FindBool(AnimatorControllerLayoutHints.HasBlendTreeTriangles) ?? HasDirectField("BlendTreeNodeConstant", "m_Triangles"),
            entry.Hints.GetBool(AnimatorControllerLayoutHints.HasTailTrailer));

        bool HasDirectField(string parentType, string field)
        {
            for (var i = 0; i < tree.Nodes.Count; i++)
            {
                if (tree.Nodes[i].Type != parentType) continue;
                var level = tree.Nodes[i].Level;
                for (var j = i + 1; j < tree.Nodes.Count && tree.Nodes[j].Level > level; j++)
                    if (tree.Nodes[j].Level == level + 1 && tree.Nodes[j].Name == field) return true;
            }
            return false;
        }
    }

    private static ControllerLayout ApplyOptions(ControllerLayout layout, AnimatorControllerReadOptions? options)
        => layout with
        {
            BlendTreeTriangles = options?.HasBlendTreeTriangles ?? layout.BlendTreeTriangles,
            BehaviourDescription = options?.HasBehaviourVectorDescription ?? layout.BehaviourDescription,
            Behaviours = options?.HasStateMachineBehaviours ?? layout.Behaviours,
            MultiThreaded = options?.HasMultiThreadedStateMachine ?? layout.MultiThreaded,
            TailTrailer = options?.HasTailTrailer ?? layout.TailTrailer,
        };
}
