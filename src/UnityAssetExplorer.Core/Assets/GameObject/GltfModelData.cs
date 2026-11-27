using UnityAssetExplorer.Core.IO;
using UnityAssetExplorer.Core.Session;

namespace UnityAssetExplorer.Core.Assets.GameObject;

/// <summary>Already converted little-endian bytes. Sources are borrowed from the export batch.</summary>
public sealed record GltfAccessorData(
    IRandomAccessSource Source, int Count, string Type, int ComponentType = 5126,
    int? Target = null, double[]? Min = null, double[]? Max = null);

public sealed record GltfSkin(
    string Name, IReadOnlyList<HierarchyNode> Joints, GltfAccessorData InverseBindMatrices,
    HierarchyNode? Skeleton = null);

public sealed record GltfAnimationChannel(
    HierarchyNode Node, string Path, GltfAccessorData Times, GltfAccessorData Values,
    string Interpolation = "LINEAR");

public sealed record GltfAnimation(string Name, IReadOnlyList<GltfAnimationChannel> Channels);

/// <summary>
/// glTF cannot play arbitrary Unity script/PPtr/event curves. The complete ANIM and original
/// serialized object are preserved in BIN, with separate explicit node/property binding metadata.
/// </summary>
public sealed record GltfClipAttachment(
    AssetEntry Entry, string Name, IRandomAccessSource Yaml, IRandomAccessSource Original,
    IReadOnlyList<GltfUnityCurveBinding> Bindings);

public sealed record GltfUnityCurveBinding(
    HierarchyNode? Node, string Path, string Property, int ClassId, uint PathHash,
    uint Attribute, byte CustomType, bool Playable);

/// <summary>Complete Unity Material metadata/raw bytes and every TexEnv image, without guessed Shader semantics.</summary>
public sealed record GltfUnityMaterial(
    AssetEntry Entry, IRandomAccessSource Json, IRandomAccessSource Original,
    IReadOnlyList<GltfUnityTexture> Textures);

/// <summary>Slot preserves duplicate property names; tiling, pointer and opaque words remain in Material JSON/raw.</summary>
public sealed record GltfUnityTexture(int Slot, string Property, GltfImage? Image);

internal sealed record PreparedGltfSubMesh(int Slot, int Mode, GltfAccessorData Indices);
internal sealed record PreparedGltfMorphTarget(IReadOnlyDictionary<string, GltfAccessorData> Attributes);
internal sealed record GltfMorphChannel(string Name, uint Hash, int FirstTarget, float[] FullWeights);
internal sealed record PreparedGltfGeometry(
    string Name, int VertexCount, IReadOnlyDictionary<string, GltfAccessorData> Attributes,
    IReadOnlyList<PreparedGltfSubMesh> SubMeshes, IReadOnlyList<PreparedGltfMorphTarget> Targets,
    IReadOnlyList<GltfMorphChannel> MorphChannels, GltfAccessorData? BindPoses, uint MaxJointIndex);
