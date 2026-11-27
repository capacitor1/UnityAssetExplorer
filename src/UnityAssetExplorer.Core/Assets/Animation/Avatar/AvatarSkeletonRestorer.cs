using System.Numerics;
using UnityAssetExplorer.Core.Assets.GameObject;

namespace UnityAssetExplorer.Core.Assets.Animation.Avatar;

/// <summary>
/// Rebuilds a renderable hierarchy for an Animator whose Transform hierarchy was optimized away.
/// The Avatar owns the bone names/local pose; the Animator's GameObject still owns its renderers.
/// </summary>
public sealed record AvatarSkeletonRestoration(
    HierarchyNode Root, IReadOnlyList<HierarchyNode> Joints);

public static class AvatarSkeletonRestorer
{
    public static AvatarSkeletonRestoration Restore(AvatarView avatar, HierarchyNode owner)
    {
        ArgumentNullException.ThrowIfNull(avatar);
        ArgumentNullException.ThrowIfNull(owner);
        var skeleton = avatar.BuildHierarchy();
        if (skeleton.Roots.Count == 0)
            throw new InvalidDataException($"Avatar '{avatar.Name}' has no skeleton root.");

        var root = skeleton.Roots[0];
        var children = new List<HierarchyNode>(root.Children);
        foreach (var extra in skeleton.Roots.Skip(1)) children.Add(extra);
        foreach (var child in owner.Children) children.Add(child);

        // The GameObject still declares the renderer components; the Avatar supplies the bones.
        // Its local transform is the model root, so compose it with the Avatar root pose.
        var transform = Compose(owner.Transform, root.Transform);
        var attached = root with
        {
            Name = string.IsNullOrEmpty(owner.Name) ? root.Name : owner.Name,
            Transform = transform,
            Entry = owner.Entry,
            GameObject = owner.GameObject,
            TransformEntry = owner.TransformEntry,
            MeshFilterEntry = owner.MeshFilterEntry,
            MeshRendererEntry = owner.MeshRendererEntry,
            SkinnedMeshRendererEntry = owner.SkinnedMeshRendererEntry,
            SkinnedMeshRenderer = owner.SkinnedMeshRenderer,
            MeshFilter = owner.MeshFilter,
            MeshRenderer = owner.MeshRenderer,
            Children = children.AsReadOnly(),
        };

        var joints = new HierarchyNode[skeleton.Joints.Count];
        for (var i = 0; i < joints.Length; i++)
            joints[i] = ReferenceEquals(skeleton.Joints[i], root) ? attached : skeleton.Joints[i];

        return new AvatarSkeletonRestoration(attached, joints);
    }

    private static TransformView? Compose(TransformView? owner, TransformView? root)
    {
        if (owner is null) return root;
        if (root is null) return owner;
        var ownerPosition = new Vector3(owner.Position.X, owner.Position.Y, owner.Position.Z);
        var ownerRotation = new Quaternion(owner.Rotation.X, owner.Rotation.Y, owner.Rotation.Z, owner.Rotation.W);
        var ownerScale = new Vector3(owner.Scale.X, owner.Scale.Y, owner.Scale.Z);
        var rootPosition = new Vector3(root.Position.X, root.Position.Y, root.Position.Z);
        var rootRotation = new Quaternion(root.Rotation.X, root.Rotation.Y, root.Rotation.Z, root.Rotation.W);
        var rootScale = new Vector3(root.Scale.X, root.Scale.Y, root.Scale.Z);
        var position = ownerPosition + Vector3.Transform(Vector3.Multiply(rootPosition, ownerScale), ownerRotation);
        var rotation = Quaternion.Normalize(ownerRotation * rootRotation);
        var scale = Vector3.Multiply(ownerScale, rootScale);
        return new TransformView(default, (rotation.X, rotation.Y, rotation.Z, rotation.W),
            (position.X, position.Y, position.Z), (scale.X, scale.Y, scale.Z), [], default, null);
    }
}
