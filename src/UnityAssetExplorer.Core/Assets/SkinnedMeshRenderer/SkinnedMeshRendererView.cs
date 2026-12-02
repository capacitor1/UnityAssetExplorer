// Standard layout: AnimeStudio/AssetStudio (MIT). See THIRD-PARTY-NOTICES.md.
using UnityAssetExplorer.Core.Assets.Common;
using UnityAssetExplorer.Core.Formats.SerializedFile;
using UnityAssetExplorer.Core.IO;
using UnityAssetExplorer.Core.IO.Buffers;
using UnityAssetExplorer.Core.Plugins;
using UnityAssetExplorer.Core.Session;

namespace UnityAssetExplorer.Core.Assets.SkinnedMeshRenderer;

/// <summary>Physical tail size for an explicitly selected layout; unknown bytes stay unknown.</summary>
public static class SkinnedMeshRendererLayoutHints
{
    public const string OpaqueTrailerSize = "skinnedMeshRenderer.opaqueTrailerSize";
    /// <summary>A float sorting fudge follows the bone pointer array and precedes blend-shape weights.</summary>
    public const string HasSortingFudge = "skinnedMeshRenderer.hasSortingFudge";
    /// <summary>The root bone pointer and local AABB/dirty flag are absent (BH3 stock layout).</summary>
    public const string HasNoRootBoneFields = "skinnedMeshRenderer.hasNoRootBoneFields";
    /// <summary>Four update flags are serialized instead of the stock offscreen + skin-normals pair.</summary>
    public const string HasUpdateBoundsAndSkinningFlags = "skinnedMeshRenderer.hasUpdateBoundsAndSkinningFlags";
    /// <summary>An <c>m_EnableVertexSkinning</c> boolean precedes the local AABB.</summary>
    public const string HasEnableVertexSkinning = "skinnedMeshRenderer.hasEnableVertexSkinning";
}

/// <summary>Renderer materials, mesh, bone pointers and blend-shape weights; no geometry is decoded here.</summary>
public sealed record SkinnedMeshRendererView(
    RendererData Renderer, PPtr Mesh, IReadOnlyList<PPtr> Bones,
    IReadOnlyList<float> BlendShapeWeights, PPtr RootBone)
{
    public PPtr GameObject => Renderer.GameObject;
    public IReadOnlyList<PPtr> Materials => Renderer.Materials;
    public IRandomAccessSource? OpaqueTrailer { get; init; }
    public long SerializedBytesConsumed { get; init; }
    /// <summary>Plugin-owned private fields; Core consumers never inspect this bag.</summary>
    public AssetExtensionBag Extensions { get; } = new();

    internal void ValidateBlendShapeWeights()
    {
        // Unity only consumes weights that have a matching mesh channel. A renderer can
        // legitimately keep stale trailing weights after the mesh's blend-shape table shrinks
        // (LOD/import edits); those extras have no channel to drive and must not block a model.
        foreach (var weight in BlendShapeWeights)
            if (!float.IsFinite(weight)) throw new InvalidDataException("Renderer blend-shape weight is nonfinite.");
    }

    /// <summary>
    /// Unity's serialized weight table can be shorter than the Mesh channel table. Missing slots
    /// have zero influence (UnityCsReference 2017.4, SkinnedMeshRendererEditor.OnBlendShapeUI).
    /// This reads that default without resizing or changing the original serialized weight table.
    /// </summary>
    internal float BlendShapeWeight(int channel) => channel < BlendShapeWeights.Count ? BlendShapeWeights[channel] : 0;

    public static SkinnedMeshRendererView Read(AssetEntry entry, CancellationToken cancellationToken = default)
        => AssetReadDispatcher.Read(entry, () => ReadStandard(entry, cancellationToken), cancellationToken);

    public static SkinnedMeshRendererView ReadStandard(AssetEntry entry, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (entry.ClassId != (int)ClassId.SkinnedMeshRenderer)
            throw new InvalidDataException($"Object {entry.PathId} is not a SkinnedMeshRenderer.");
        return ReadObject(entry.Open(), UnityVersion.Parse(entry.File.UnityVersion), entry.File.Index.Header.Version,
            entry.File.Index.Header.Endianess == 0 ? ByteOrder.LittleEndian : ByteOrder.BigEndian,
            entry.File.TargetPlatform, entry.Hints, cancellationToken);
    }

    internal static SkinnedMeshRendererView ReadObject(IRandomAccessSource source, UnityVersion version,
        uint fileVersion, ByteOrder order, int targetPlatform = 19, AssetHints? hints = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        cancellationToken.ThrowIfCancellationRequested();
        var trailerSize = hints?.GetInt(SkinnedMeshRendererLayoutHints.OpaqueTrailerSize) ?? 0;
        ArgumentOutOfRangeException.ThrowIfNegative(trailerSize);
        var cursor = new SourceCursor(source, 0, source.Length, order,
            bufferSize: (int)Math.Min(source.Length, 4096), cancellationToken: cancellationToken);
        var pptrSize = fileVersion >= 14 ? 12 : 8;
        var sortingFudge = hints?.GetBool(SkinnedMeshRendererLayoutHints.HasSortingFudge) == true ? 4 : 0;
        var hasRootBoneFields = hints?.GetBool(SkinnedMeshRendererLayoutHints.HasNoRootBoneFields) != true;
        var rootBoneBytes = hasRootBoneFields ? 4 + pptrSize + 28L : 0;
        var skinTail = (version.AtLeast(4, 3) ? rootBoneBytes : 0) + sortingFudge;
        var renderer = RendererReader.Read(cursor, version, fileVersion, targetPlatform, hints,
            8 + pptrSize + 4 + skinTail + trailerSize);
        cursor.Skip(4); // m_Quality
        cursor.Skip(hints?.GetBool(SkinnedMeshRendererLayoutHints.HasUpdateBoundsAndSkinningFlags) == true ? 4 : 2);
        cursor.Align(4);
        if (version.Major == 2 && version.Minor < 6) cursor.Skip(fileVersion >= 14 ? 12 : 8);
        var mesh = PPtr.Read(ref cursor, fileVersion);
        var boneCount = cursor.ReadCount(pptrSize, trailingBytes: skinTail + trailerSize);
        var bones = new PPtr[ArrayCapacity.Length(boneCount)];
        for (var i = 0; i < bones.Length; i++) bones[i] = PPtr.Read(ref cursor, fileVersion);
        if (sortingFudge != 0) cursor.Skip(4); // m_SortingFudge
        float[] weights = [];
        PPtr root = default;
        if (version.AtLeast(4, 3))
        {
            var weightCount = cursor.ReadCount(4, trailingBytes: (hasRootBoneFields ? pptrSize + 28L : 0) + trailerSize);
            weights = new float[ArrayCapacity.Length(weightCount)];
            for (var i = 0; i < weights.Length; i++) weights[i] = cursor.ReadSingle();
            if (hasRootBoneFields)
            {
                root = PPtr.Read(ref cursor, fileVersion);
                if (hints?.GetBool(SkinnedMeshRendererLayoutHints.HasEnableVertexSkinning) == true)
                {
                    cursor.Skip(1); // m_EnableVertexSkinning
                    cursor.Align(4);
                }
                cursor.Skip(24); // local AABB
                cursor.Skip(1); // m_DirtyAABB
                cursor.Align(4);
            }
        }
        var padding = cursor.Remaining - trailerSize;
        if (padding is < 0 or > 3)
            throw new InvalidDataException($"SkinnedMeshRenderer layout consumed {cursor.Position} of {cursor.Length} bytes; " +
                $"expected exactly {trailerSize} declared opaque trailer bytes.");
        var trailer = trailerSize == 0 ? null : cursor.ReadSlice(trailerSize);
        var consumed = cursor.Position;
        cursor.Skip(padding); // Unity's 4-byte object alignment, included in the serialized size
        return new(renderer, mesh, bones, weights, root)
        { OpaqueTrailer = trailer, SerializedBytesConsumed = consumed };
    }
}
