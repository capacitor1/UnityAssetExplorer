using UnityAssetExplorer.Core.Assets.Animation.Avatar;
using UnityAssetExplorer.Core.Assets.GameObject;
using UnityAssetExplorer.Core.Export;
using UnityAssetExplorer.Core.Session;

namespace UnityAssetExplorer.Core.Assets.Animation.Animator;

/// <summary>Public model assembly API shared by the exporter, future GUI and development benchmarks.</summary>
public static class AnimatorModelBuilder
{
    public static GltfScene Build(AssetEntry entry, AnimatorExportPlan plan, ExportOptions options,
        ModelExportResources resources, CancellationToken cancellationToken = default)
    {
        var view = plan.GetView(entry);
        var node = plan.GetNode(entry);
        var hierarchy = plan.GetHierarchy(entry);
        IReadOnlyList<HierarchyNode>? avatarJoints = null;
        HierarchyPlan? buildHierarchy = hierarchy;
        if (!view.HasTransformHierarchy)
        {
            // Optimized Game Objects keep the Avatar's skeleton instead of serializing bone Transforms.
            // The Avatar is standard Unity data; only the component layout differs between builds.
            var avatarEntry = plan.ResolveAvatar(entry);
            if (avatarEntry is not null)
            {
                var restored = AvatarSkeletonRestorer.Restore(
                    AvatarView.Read(avatarEntry, cancellationToken), node);
                node = restored.Root;
                avatarJoints = restored.Joints;
                buildHierarchy = null;
            }
            else if (node.Children.Count == 0)
            {
                throw new InvalidDataException(
                    "Animator declares an optimized transform hierarchy, but its Avatar is unavailable " +
                    "and the GameObject has no serialized children to export.");
            }
        }

        using var model = GltfSceneBuilder.Build(resources, node, buildHierarchy, avatarJoints, cancellationToken);
        // A synthetic Avatar hierarchy has no serialized Transform entries, so path-based clip
        // binding cannot address it; export the static model rather than emitting wrong curves.
        var clips = avatarJoints is null ? plan.Clips(entry, options) : [];
        var bound = clips.Count == 0 ? model : AnimatorClipBinder.Bind(model, plan.Paths(entry), clips, resources, cancellationToken);
        var root = bound.Root;
        if (buildHierarchy is not null)
        {
            var ancestor = buildHierarchy.GetParent(node);
            while (ancestor is not null)
            {
                cancellationToken.ThrowIfCancellationRequested();
                root = new HierarchyNode(ancestor.PathId, ancestor.Name, ancestor.Transform, [root]);
                ancestor = buildHierarchy.GetParent(ancestor);
            }
        }
        return new(root, bound.Meshes, bound.NodeMeshes, bound.Materials)
        {
            Skins = bound.Skins, NodeSkins = bound.NodeSkins, NodeWeights = bound.NodeWeights,
            ExtraRoots = bound.ExtraRoots, MeshAttachments = bound.MeshAttachments,
            Animations = bound.Animations, AnimationClips = bound.AnimationClips,
        };
    }
}
