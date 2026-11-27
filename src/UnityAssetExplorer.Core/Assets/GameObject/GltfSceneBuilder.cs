using UnityAssetExplorer.Core.Assets.Common;
using UnityAssetExplorer.Core.Diagnostics;
using UnityAssetExplorer.Core.Formats.SerializedFile;
using UnityAssetExplorer.Core.IO.Cache;
using UnityAssetExplorer.Core.Session;

namespace UnityAssetExplorer.Core.Assets.GameObject;

/// <summary>Scene assembly is distinct from Mesh OBJ export and from animation decoding.</summary>
public static class GltfSceneBuilder
{
    /// <summary>Convenience operation. Dispose the returned scene before disposing its cache.</summary>
    public static GltfScene Build(AssetCatalog catalog, HierarchyNode root, DiagnosticBag diagnostics,
        TempCache cache, CancellationToken cancellationToken = default)
    {
        var resources = new ModelExportResources(catalog, cache, diagnostics, cancellationToken);
        try { return WithResources(Build(resources, root, null, cancellationToken: cancellationToken), resources); }
        catch { resources.Dispose(); throw; }
    }

    public static GltfScene Build(ModelExportResources resources, HierarchyNode root,
        HierarchyPlan? hierarchy = null, IReadOnlyList<HierarchyNode>? avatarJoints = null,
        CancellationToken cancellationToken = default)
        => new Builder(resources, hierarchy, avatarJoints, cancellationToken).Build(root);

    private static GltfScene WithResources(GltfScene scene, ModelExportResources resources)
        => new(scene.Root, scene.Meshes, scene.NodeMeshes, scene.Materials)
        { Skins = scene.Skins, NodeSkins = scene.NodeSkins, NodeWeights = scene.NodeWeights,
            ExtraRoots = scene.ExtraRoots, MeshAttachments = scene.MeshAttachments, OwnedResources = resources };

    private sealed class Builder(ModelExportResources resources, HierarchyPlan? hierarchy,
        IReadOnlyList<HierarchyNode>? avatarJoints = null, CancellationToken ct = default)
    {
        private readonly List<GltfMesh> _meshes = [];
        private readonly List<GltfMaterial> _materials = [];
        private readonly List<GltfSkin> _skins = [];
        private readonly Dictionary<GltfMaterial, int> _materialIndices = new(ReferenceEqualityComparer.Instance);
        private readonly Dictionary<HierarchyNode, GltfMesh> _nodeMeshes = new(ReferenceEqualityComparer.Instance);
        private readonly Dictionary<HierarchyNode, GltfSkin> _nodeSkins = new(ReferenceEqualityComparer.Instance);
        private readonly Dictionary<HierarchyNode, float[]> _nodeWeights = new(ReferenceEqualityComparer.Instance);
        private readonly HashSet<HierarchyNode> _nodes = new(ReferenceEqualityComparer.Instance);
        private readonly List<HierarchyNode> _extraRoots = [];
        private readonly Dictionary<HierarchyNode, HierarchyNode> _attachments = new(ReferenceEqualityComparer.Instance);

        public GltfScene Build(HierarchyNode root)
        {
            var stack = new Stack<HierarchyNode>();
            var ordered = new List<HierarchyNode>();
            stack.Push(root);
            while (stack.TryPop(out var node))
            {
                ct.ThrowIfCancellationRequested();
                if (!_nodes.Add(node)) throw new InvalidDataException("Model hierarchy is cyclic or shares a child.");
                ordered.Add(node);
                for (var i = node.Children.Count - 1; i >= 0; i--) stack.Push(node.Children[i]);
            }
            resources.PrepareScene(ordered, ct);
            foreach (var node in ordered) AddMesh(node);
            return new(root, _meshes.AsReadOnly(), _nodeMeshes, _materials.AsReadOnly())
            { Skins = _skins.AsReadOnly(), NodeSkins = _nodeSkins, NodeWeights = _nodeWeights,
                ExtraRoots = _extraRoots.AsReadOnly(), MeshAttachments = _attachments };
        }

        private void AddMesh(HierarchyNode node)
        {
            try { AddMeshCore(node); }
            catch (Exception ex) when (node.SkinnedMeshRendererEntry is not null &&
                ex is InvalidDataException or NotSupportedException)
            {
                resources.Report(node.SkinnedMeshRendererEntry, ex.Message, ex);
                throw;
            }
        }

        private void AddMeshCore(HierarchyNode node)
        {
            ct.ThrowIfCancellationRequested();
            var skinned = node.SkinnedMeshRenderer;
            var filter = node.MeshFilter;
            if (skinned is null && filter is null) return;
            if (skinned is not null && filter is not null)
                throw new InvalidDataException("One node declares both static and skinned mesh bindings; refusing to mix them.");
            var pointer = skinned?.Mesh ?? filter!.Mesh;
            if (pointer.IsNull) return;
            var owner = node.SkinnedMeshRendererEntry ?? node.MeshFilterEntry ?? node.Entry
                ?? throw new InvalidDataException("Mesh binding has no declaring file identity.");
            var entry = resources.Catalog.Resolve(pointer, owner.File);
            if (entry is null || entry.ClassId != (int)ClassId.Mesh)
            { resources.Report(owner, $"Mesh {pointer} is unavailable or has the wrong type."); return; }
            var geometry = resources.Geometry(entry);
            if (geometry is null || geometry.SubMeshes.Count == 0) return;
            skinned?.ValidateBlendShapeWeights();
            var renderer = skinned?.Renderer ?? node.MeshRenderer?.Renderer;
            if (renderer is { SubMeshCount: > 0 } || renderer?.SubsetIndices.Count > 0)
                throw new NotSupportedException("Static-batched meshes require coordinate unbaking; refusing to apply a node transform twice.");
            var rendererOwner = node.SkinnedMeshRendererEntry ?? node.MeshRendererEntry ?? node.Entry ?? owner;
            var primitives = new List<GltfPrimitive>();
            foreach (var subMesh in geometry.SubMeshes)
            {
                var material = Material(renderer, subMesh.Slot, rendererOwner);
                primitives.Add(new(subMesh.Indices, material, subMesh.Mode));
            }
            if (renderer is not null && renderer.Materials.Count > geometry.SubMeshes[^1].Slot + 1)
            {
                var last = geometry.SubMeshes[^1];
                for (var slot = last.Slot + 1; slot < renderer.Materials.Count; slot++)
                    primitives.Add(new(last.Indices, Material(renderer, slot, rendererOwner), last.Mode));
            }
            var mesh = new GltfMesh(geometry.Name, geometry, primitives.AsReadOnly());
            var usesAvatarJoints = skinned is { Bones.Count: 0 } &&
                geometry.BindPoses is { Count: > 0 } && avatarJoints is { Count: > 0 };
            var meshNode = node;
            if (skinned is not null && geometry.BindPoses is { Count: > 0 } &&
                (skinned.Bones.Count > 0 || usesAvatarJoints))
            {
                // Unity GO TRS still drives its skeleton/children. glTF skin placement is driven
                // by joints × bind poses, so use a separate identity mesh node instead of
                // dropping GO TRS or applying it twice to skinned geometry.
                meshNode = new(node.PathId, node.Name + ".Mesh", null, []);
                _extraRoots.Add(meshNode); _attachments.Add(node, meshNode);
            }
            _meshes.Add(mesh); _nodeMeshes.Add(meshNode, mesh);
            if (geometry.Targets.Count > 0)
            {
                var weights = new float[geometry.Targets.Count];
                for (var i = 0; i < geometry.MorphChannels.Count; i++)
                    SetMorphWeights(weights, geometry.MorphChannels[i], skinned?.BlendShapeWeight(i) ?? 0);
                _nodeWeights.Add(meshNode, weights);
            }
            if (skinned is null || (skinned.Bones.Count == 0 && !usesAvatarJoints))
            {
                if (skinned?.Bones.Count == 0 && geometry.BindPoses is not null)
                    throw new InvalidDataException("Skinned mesh has bind poses but its renderer has no bones.");
                return;
            }
            if (geometry.BindPoses is null)
                throw new InvalidDataException("Skinned renderer has bones but the mesh has no bind poses.");
            var jointCount = skinned.Bones.Count > 0 ? skinned.Bones.Count : geometry.BindPoses.Count;
            if (geometry.BindPoses.Count != jointCount)
                throw new InvalidDataException("Skinned renderer/bind-pose counts are invalid or the hierarchy is unavailable.");
            if (hierarchy is null && !usesAvatarJoints)
                throw new InvalidDataException("Skinned renderer/bind-pose counts are invalid or the hierarchy is unavailable.");
            if (geometry.MaxJointIndex >= jointCount)
                throw new InvalidDataException("Mesh joint index exceeds the renderer bone table.");
            var joints = new HierarchyNode[jointCount];
            for (var i = 0; i < joints.Length; i++)
            {
                HierarchyNode? joint = null;
                if (i < skinned.Bones.Count)
                {
                    var bone = resources.Catalog.Resolve(skinned.Bones[i], owner.File);
                    joint = bone is null ? null : hierarchy?.GetTransformNode(bone);
                }
                if (joint is null && avatarJoints is not null && i < avatarJoints.Count) joint = avatarJoints[i];
                if (joint is null || !_nodes.Contains(joint))
                    throw new InvalidDataException("Skin joint is missing, malformed or outside the exported Animator subtree.");
                joints[i] = joint;
            }
            var rootEntry = resources.Catalog.Resolve(skinned.RootBone, owner.File);
            var skeleton = rootEntry is null ? null : hierarchy?.GetTransformNode(rootEntry);
            if (skeleton is null && avatarJoints is { Count: > 0 }) skeleton = avatarJoints[0];
            if (skeleton is not null && !_nodes.Contains(skeleton)) skeleton = null;
            var skin = new GltfSkin(node.Name, joints, geometry.BindPoses, skeleton);
            _skins.Add(skin); _nodeSkins.Add(meshNode, skin);
        }

        private int Material(RendererData? renderer, int slot, AssetEntry owner)
        {
            var material = GltfMaterial.Default;
            if (renderer is { Materials.Count: > 0 })
            {
                var pointer = renderer.Materials[Math.Min(slot, renderer.Materials.Count - 1)];
                if (!pointer.IsNull)
                {
                    var entry = resources.Catalog.Resolve(pointer, owner.File);
                    if (entry is null || entry.ClassId != (int)ClassId.Material)
                        resources.Report(owner, $"Material {pointer} is unavailable.");
                    else
                    {
                        try { material = resources.Material(entry); }
                        catch (Exception ex) when (ModelExportResources.IsDeferredFailure(ex) || ex is FileNotFoundException)
                        { resources.Report(entry, ex.Message, ex); }
                    }
                }
            }
            if (!_materialIndices.TryGetValue(material, out var index))
            { index = _materials.Count; _materials.Add(material); _materialIndices.Add(material, index); }
            return index;
        }
    }

    internal static void SetMorphWeights(Span<float> destination, GltfMorphChannel channel, float weight)
    {
        if (!float.IsFinite(weight)) throw new InvalidDataException("Blend-shape weight is nonfinite.");
        var full = channel.FullWeights;
        if (full.Length == 0) return;
        destination.Slice(channel.FirstTarget, full.Length).Clear();
        if (full.Length == 1 || weight <= full[0])
        { destination[channel.FirstTarget] = weight / full[0]; return; }
        var right = 1;
        while (right < full.Length - 1 && full[right] < weight) right++;
        var blend = (weight - full[right - 1]) / (full[right] - full[right - 1]);
        destination[channel.FirstTarget + right - 1] = 1 - blend;
        destination[channel.FirstTarget + right] = blend;
    }
}
