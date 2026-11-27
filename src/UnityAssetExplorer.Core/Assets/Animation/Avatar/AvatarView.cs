// Standard Unity Avatar field order: AnimeStudio/Classes/Avatar.cs (MIT). See THIRD-PARTY-NOTICES.md.
using System.Numerics;
using UnityAssetExplorer.Core.Assets.Common;
using UnityAssetExplorer.Core.Assets.GameObject;
using UnityAssetExplorer.Core.Formats.SerializedFile;
using UnityAssetExplorer.Core.IO;
using UnityAssetExplorer.Core.IO.Buffers;
using UnityAssetExplorer.Core.Plugins;
using UnityAssetExplorer.Core.Session;

namespace UnityAssetExplorer.Core.Assets.Animation.Avatar;

/// <summary>Physical Avatar layout facts selected by a plugin's serialized-type metadata.</summary>
public static class AvatarLayoutHints
{
    /// <summary>A UInt8 root-motion-next-level flag follows the root-motion skeleton index table.</summary>
    public const string HasUseNextLevelForRootMotionSkeleton = "avatar.hasUseNextLevelForRootMotionSkeleton";
}

/// <summary>One avatar skeleton node. Parent indices are local to <see cref="AvatarView.Skeleton"/>.</summary>
public readonly record struct AvatarSkeletonNode(int ParentIndex, uint NameId, string Path)
{
    public string Name
    {
        get
        {
            var slash = Path.LastIndexOf('/');
            return slash < 0 ? Path : Path[(slash + 1)..];
        }
    }
}

/// <summary>Local position/rotation/scale from an avatar pose.</summary>
public readonly record struct AvatarTransform(Vector3 Position, Quaternion Rotation, Vector3 Scale)
{
    public static AvatarTransform Identity => new(Vector3.Zero, Quaternion.Identity, Vector3.One);
}

/// <summary>One skeleton entry from the avatar's human description.</summary>
public readonly record struct AvatarSkeletonBone(string Name, string ParentName, AvatarTransform Transform);

/// <summary>
/// A standard Unity <c>Avatar</c>. The skeleton, default pose and hash-to-path table are enough to
/// rebuild an optimized (transform-less) bone hierarchy; no humanoid interpretation is required.
/// </summary>
public sealed class AvatarView
{
    private AvatarView(
        string name, uint avatarSize,
        IReadOnlyList<AvatarSkeletonNode> skeleton,
        IReadOnlyList<AvatarTransform> skeletonPose,
        IReadOnlyList<AvatarTransform> defaultPose,
        IReadOnlyList<uint> skeletonNameIds,
        IReadOnlyDictionary<uint, string> tos,
        IReadOnlyList<AvatarSkeletonBone> humanSkeleton,
        string? rootMotionBoneName,
        long serializedBytesConsumed)
    {
        Name = name;
        AvatarSize = avatarSize;
        Skeleton = skeleton;
        SkeletonPose = skeletonPose;
        DefaultPose = defaultPose;
        SkeletonNameIds = skeletonNameIds;
        Tos = tos;
        HumanSkeleton = humanSkeleton;
        RootMotionBoneName = rootMotionBoneName;
        SerializedBytesConsumed = serializedBytesConsumed;
    }

    public string Name { get; }
    public uint AvatarSize { get; }
    public IReadOnlyList<AvatarSkeletonNode> Skeleton { get; }
    public IReadOnlyList<AvatarTransform> SkeletonPose { get; }
    public IReadOnlyList<AvatarTransform> DefaultPose { get; }
    public IReadOnlyList<uint> SkeletonNameIds { get; }
    public IReadOnlyDictionary<uint, string> Tos { get; }
    public IReadOnlyList<AvatarSkeletonBone> HumanSkeleton { get; }
    public string? RootMotionBoneName { get; }
    public long SerializedBytesConsumed { get; }

    public static AvatarView Read(AssetEntry entry, CancellationToken cancellationToken = default)
        => AssetReadDispatcher.Read(entry, () => ReadStandard(entry, cancellationToken), cancellationToken);

    public static AvatarView ReadStandard(AssetEntry entry, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (entry.ClassId != (int)ClassId.Avatar)
            throw new InvalidDataException($"Object {entry.PathId} is not an Avatar.");
        var order = entry.File.Index.Header.Endianess != 0 ? ByteOrder.BigEndian : ByteOrder.LittleEndian;
        return ReadObject(entry.Open(), UnityVersion.Parse(entry.File.UnityVersion),
            entry.File.Index.Header.Version, order, entry.File.TargetPlatform, entry.Hints, cancellationToken);
    }

    internal static AvatarView ReadObject(IRandomAccessSource source, UnityVersion version, uint fileVersion,
        ByteOrder order, int targetPlatform, CancellationToken cancellationToken)
        => ReadObject(source, version, fileVersion, order, targetPlatform, null, cancellationToken);

    internal static AvatarView ReadObject(IRandomAccessSource source, UnityVersion version, uint fileVersion,
        ByteOrder order, int targetPlatform = 19, AssetHints? hints = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        cancellationToken.ThrowIfCancellationRequested();
        var cursor = new SourceCursor(source, 0, source.Length, order,
            bufferSize: (int)Math.Min(source.Length, 4096), cancellationToken: cancellationToken);
        SerializedObjectHeader.SkipEditorExtension(cursor, fileVersion, targetPlatform);

        var name = cursor.ReadAlignedString();
        var avatarSize = cursor.ReadUInt32();

        var (parents, ids) = ReadSkeleton(cursor, version);
        var skeletonPose = ReadPose(cursor);
        var defaultPose = version.AtLeast(4, 3) ? ReadPose(cursor) : [];
        var skeletonNameIds = version.AtLeast(4, 3) ? ReadUInts(cursor) : [];
        SkipHuman(cursor, version);
        ReadInts(cursor); // m_HumanSkeletonIndexArray
        if (version.AtLeast(4, 3)) ReadInts(cursor); // m_HumanSkeletonReverseIndexArray
        cursor.Skip(4); // m_RootMotionBoneIndex
        SkipTransform(cursor); // m_RootMotionBoneX
        if (version.AtLeast(4, 3))
        {
            ReadSkeleton(cursor, version);
            ReadPose(cursor);
            ReadInts(cursor);
        }

        if (hints?.GetBool(AvatarLayoutHints.HasUseNextLevelForRootMotionSkeleton) == true)
            cursor.Skip(1); // m_UseNextLevelForRootMotionSkeleton

        cursor.Align(4);
        var tos = ReadTos(cursor);

        var humanSkeleton = new List<AvatarSkeletonBone>();
        string? rootMotionBoneName = null;
        if (version.AtLeast(2019))
        {
            (humanSkeleton, rootMotionBoneName) = ReadHumanDescription(cursor);
        }

        var skeleton = new AvatarSkeletonNode[ArrayCapacity.Length(parents.Length)];
        for (var i = 0; i < skeleton.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var parent = parents[i];
            if (parent < -1 || parent >= skeleton.Length)
                throw new InvalidDataException($"Avatar skeleton node {i} has parent index {parent}.");
            if (parent == i)
                throw new InvalidDataException($"Avatar skeleton node {i} is its own parent.");
            var path = tos.GetValueOrDefault(ids[i]) ?? string.Empty;
            skeleton[i] = new(parent, ids[i], path);
        }

        if (skeletonPose.Length != 0 && skeletonPose.Length != skeleton.Length)
            throw new InvalidDataException(
                $"Avatar skeleton has {skeleton.Length} nodes but its pose has {skeletonPose.Length} transforms.");

        if (cursor.Remaining != 0)
            throw new InvalidDataException(
                $"Avatar layout consumed {cursor.Position} of {cursor.Length} bytes; the object does not match the standard Avatar layout.");

        return new AvatarView(name, avatarSize, skeleton, skeletonPose, defaultPose, skeletonNameIds, tos,
            humanSkeleton.AsReadOnly(), rootMotionBoneName, cursor.Position);
    }

    /// <summary>Builds a transform hierarchy from the avatar's own pose. Roots are nodes with parent -1.</summary>
    public AvatarSkeletonHierarchy BuildHierarchy()
    {
        var count = Skeleton.Count;
        var children = new List<int>[count];
        for (var i = 0; i < count; i++) children[i] = [];
        var roots = new List<int>();
        for (var i = 0; i < count; i++)
        {
            var parent = Skeleton[i].ParentIndex;
            if (parent < 0) roots.Add(i);
            else children[parent].Add(i);
        }

        // Iterative post-order with a tri-state marker; a cycle or an unreachable node is corrupt.
        var state = new byte[count]; // 0 unseen, 1 on stack, 2 emitted
        var order = new List<int>(count);
        var stack = new Stack<(int Index, bool Exit)>();
        foreach (var root in roots) stack.Push((root, false));
        while (stack.TryPop(out var work))
        {
            var index = work.Index;
            if (work.Exit)
            {
                state[index] = 2;
                order.Add(index);
                continue;
            }
            if (state[index] == 2) continue;
            if (state[index] == 1)
                throw new InvalidDataException($"Avatar skeleton contains a cycle at node {index}.");
            state[index] = 1;
            stack.Push((index, true));
            for (var i = children[index].Count - 1; i >= 0; i--) stack.Push((children[index][i], false));
        }
        if (order.Count != count)
        {
            var missing = Array.FindIndex(state, static value => value != 2);
            throw new InvalidDataException($"Avatar skeleton node {missing} is not reachable from a root.");
        }

        var nodes = new HierarchyNode?[count];
        foreach (var index in order)
        {
            var childNodes = new HierarchyNode[children[index].Count];
            for (var i = 0; i < childNodes.Length; i++)
                childNodes[i] = nodes[children[index][i]]
                    ?? throw new InvalidDataException("Avatar skeleton child was not built.");
            var transform = index < SkeletonPose.Count ? SkeletonPose[index] : AvatarTransform.Identity;
            nodes[index] = new HierarchyNode(SyntheticPathId(index), Skeleton[index].Name, new TransformView(
                default, (transform.Rotation.X, transform.Rotation.Y, transform.Rotation.Z, transform.Rotation.W),
                (transform.Position.X, transform.Position.Y, transform.Position.Z),
                (transform.Scale.X, transform.Scale.Y, transform.Scale.Z), [], default, null),
                childNodes);
        }

        var built = new HierarchyNode[count];
        for (var i = 0; i < count; i++)
            built[i] = nodes[i] ?? throw new InvalidDataException("Avatar skeleton node was not built.");
        var builtRoots = new HierarchyNode[roots.Count];
        for (var i = 0; i < builtRoots.Length; i++) builtRoots[i] = built[roots[i]];
        return new AvatarSkeletonHierarchy(builtRoots, built);
    }

    private static long SyntheticPathId(int index)
        => unchecked(0x4000_0000_0000_0000L + index);

    private static (int[] Parents, uint[] Ids) ReadSkeleton(SourceCursor cursor, UnityVersion version)
    {
        var count = cursor.ReadCount(8);
        var parents = new int[ArrayCapacity.Length(count)];
        for (var i = 0; i < parents.Length; i++)
        {
            parents[i] = cursor.ReadInt32();
            cursor.Skip(4); // m_AxesId
        }
        var ids = ReadUInts(cursor);
        var axesSize = version.AtLeast(5, 4) ? 76 : 88;
        var axes = cursor.ReadCount(axesSize);
        cursor.Skip((long)axes * axesSize);
        return (parents, ids);
    }

    private static AvatarTransform[] ReadPose(SourceCursor cursor)
    {
        var count = cursor.ReadCount(40);
        var transforms = new AvatarTransform[ArrayCapacity.Length(count)];
        for (var i = 0; i < transforms.Length; i++) transforms[i] = ReadTransform(cursor);
        return transforms;
    }

    private static AvatarTransform ReadTransform(SourceCursor cursor)
        => new(new Vector3(cursor.ReadSingle(), cursor.ReadSingle(), cursor.ReadSingle()),
            new Quaternion(cursor.ReadSingle(), cursor.ReadSingle(), cursor.ReadSingle(), cursor.ReadSingle()),
            new Vector3(cursor.ReadSingle(), cursor.ReadSingle(), cursor.ReadSingle()));

    private static void SkipTransform(SourceCursor cursor)
    {
        cursor.Skip(40);
    }

    private static uint[] ReadUInts(SourceCursor cursor)
    {
        var count = cursor.ReadCount(4);
        var values = new uint[ArrayCapacity.Length(count)];
        for (var i = 0; i < values.Length; i++) values[i] = cursor.ReadUInt32();
        return values;
    }

    private static int[] ReadInts(SourceCursor cursor)
    {
        var count = cursor.ReadCount(4);
        var values = new int[ArrayCapacity.Length(count)];
        for (var i = 0; i < values.Length; i++) values[i] = cursor.ReadInt32();
        return values;
    }

    private static float[] ReadFloats(SourceCursor cursor)
    {
        var count = cursor.ReadCount(4);
        var values = new float[ArrayCapacity.Length(count)];
        for (var i = 0; i < values.Length; i++) values[i] = cursor.ReadSingle();
        return values;
    }

    private static void SkipHuman(SourceCursor cursor, UnityVersion version)
    {
        SkipTransform(cursor); // m_RootX
        ReadSkeleton(cursor, version);
        ReadPose(cursor);
        ReadInts(cursor); // m_LeftHand.m_HandBoneIndex
        ReadInts(cursor); // m_RightHand.m_HandBoneIndex
        if (!version.AtLeast(2018, 2))
        {
            var handles = cursor.ReadCount(48);
            cursor.Skip((long)handles * 48);
            var colliders = cursor.ReadCount(72);
            cursor.Skip((long)colliders * 72);
        }
        ReadInts(cursor); // m_HumanBoneIndex
        ReadFloats(cursor); // m_HumanBoneMass
        if (!version.AtLeast(2018, 2)) ReadInts(cursor); // m_ColliderIndex
        cursor.Skip(8 * 4); // scale and twist/stretch settings
        cursor.Skip(version.AtLeast(5, 2) ? 3 : 2); // hand flags + TDoF
        cursor.Align(4);
    }

    private static Dictionary<uint, string> ReadTos(SourceCursor cursor)
    {
        var count = cursor.ReadCount(8);
        var tos = new Dictionary<uint, string>(count);
        for (var i = 0; i < count; i++)
        {
            var key = cursor.ReadUInt32();
            var value = cursor.ReadAlignedString();
            if (!tos.TryAdd(key, value))
                throw new InvalidDataException($"Avatar TOS table repeats hash 0x{key:X8}.");
        }
        return tos;
    }

    private static (List<AvatarSkeletonBone> Skeleton, string? RootMotionBoneName) ReadHumanDescription(SourceCursor cursor)
    {
        var humanCount = cursor.ReadCount(52);
        for (var i = 0; i < humanCount; i++)
        {
            cursor.ReadAlignedString(); // m_BoneName
            cursor.ReadAlignedString(); // m_HumanName
            SkipVector3(cursor); SkipVector3(cursor); SkipVector3(cursor);
            cursor.Skip(4); // m_Length
            cursor.Skip(1); // m_Modified
            cursor.Align(4);
        }

        var skeletonCount = cursor.ReadCount(48);
        var skeleton = new List<AvatarSkeletonBone>(skeletonCount);
        for (var i = 0; i < skeletonCount; i++)
        {
            var boneName = cursor.ReadAlignedString();
            var parentName = cursor.ReadAlignedString();
            var position = new Vector3(cursor.ReadSingle(), cursor.ReadSingle(), cursor.ReadSingle());
            var rotation = new Quaternion(cursor.ReadSingle(), cursor.ReadSingle(), cursor.ReadSingle(), cursor.ReadSingle());
            var scale = new Vector3(cursor.ReadSingle(), cursor.ReadSingle(), cursor.ReadSingle());
            skeleton.Add(new(boneName, parentName, new(position, rotation, scale)));
        }

        cursor.Skip(8 * 4); // twist/stretch/scale settings
        var rootMotionBoneName = cursor.ReadAlignedString();
        cursor.Skip(3); // translation DoF / extra root / skeleton has parents
        cursor.Align(4);
        return (skeleton, string.IsNullOrEmpty(rootMotionBoneName) ? null : rootMotionBoneName);
    }

    private static void SkipVector3(SourceCursor cursor)
    {
        cursor.Skip(12);
    }
}

/// <summary>Avatar skeleton roots and the flat index-ordered node table used for skin joint mapping.</summary>
public sealed record AvatarSkeletonHierarchy(
    IReadOnlyList<HierarchyNode> Roots,
    IReadOnlyList<HierarchyNode> Joints);
