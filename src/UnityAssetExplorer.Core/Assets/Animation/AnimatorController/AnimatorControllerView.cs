using UnityAssetExplorer.Core.Assets.Common;
using UnityAssetExplorer.Core.Formats.SerializedFile;
using UnityAssetExplorer.Core.IO;
using UnityAssetExplorer.Core.IO.Buffers;
using UnityAssetExplorer.Core.Plugins;
using UnityAssetExplorer.Core.Session;

namespace UnityAssetExplorer.Core.Assets.Animation.AnimatorController;

/// <summary>
/// An <c>AnimatorController</c>: its path-hash table (<c>m_TOS</c>) and the clip list at the end of
/// the object. The controller state machine is validated structurally but not retained; exporting
/// animations only needs the clip pointers and the path table.
/// </summary>
public sealed partial class AnimatorControllerView
{
    public readonly record struct BehaviourRange(uint StateId, int LayerIndex, uint StartIndex, uint Count);

    private AnimatorControllerView(
        string name,
        IReadOnlyDictionary<uint, string> tos,
        IReadOnlyList<PPtr> animationClips,
        bool? evaluateTransitionsOnStart, uint runtimeSize,
        IReadOnlyList<bool> stateMachineEvaluateTransitions,
        IReadOnlyList<BehaviourRange> behaviourRanges, IReadOnlyList<uint> behaviourIndices,
        IReadOnlyList<PPtr> stateMachineBehaviours, bool? multiThreadedStateMachine,
        IReadOnlyList<ControllerBlendTreeTriangleTable> blendTreeTriangles,
        IRandomAccessSource originalSource, long serializedBytesConsumed,
        IRandomAccessSource? opaqueTail)
    {
        Name = name;
        Tos = tos;
        AnimationClips = animationClips;
        EvaluateTransitionsOnStart = evaluateTransitionsOnStart;
        RuntimeControllerSize = runtimeSize;
        StateMachineEvaluateTransitionsOnStart = stateMachineEvaluateTransitions;
        StateMachineBehaviourRanges = behaviourRanges;
        StateMachineBehaviourIndices = behaviourIndices;
        StateMachineBehaviours = stateMachineBehaviours;
        MultiThreadedStateMachine = multiThreadedStateMachine;
        BlendTreeTriangleTables = blendTreeTriangles;
        OriginalSource = originalSource;
        SerializedBytesConsumed = serializedBytesConsumed;
        OpaqueTail = opaqueTail;
    }

    public string Name { get; }

    public IReadOnlyDictionary<uint, string> Tos { get; }

    public IReadOnlyList<PPtr> AnimationClips { get; }
    public bool? EvaluateTransitionsOnStart { get; }
    public uint RuntimeControllerSize { get; }
    public IReadOnlyList<bool> StateMachineEvaluateTransitionsOnStart { get; }
    public IReadOnlyList<BehaviourRange> StateMachineBehaviourRanges { get; }
    public IReadOnlyList<uint> StateMachineBehaviourIndices { get; }
    public IReadOnlyList<PPtr> StateMachineBehaviours { get; }
    public bool? MultiThreadedStateMachine { get; }
    public IReadOnlyList<ControllerBlendTreeTriangleTable> BlendTreeTriangleTables { get; }
    public IRandomAccessSource OriginalSource { get; }
    public long SerializedBytesConsumed { get; }
    /// <summary>Borrowed bytes after the clip table that this layout does not interpret.</summary>
    public IRandomAccessSource? OpaqueTail { get; }

    public static AnimatorControllerView Read(AssetEntry entry, CancellationToken cancellationToken = default)
        => AssetReadDispatcher.Read(entry, () => ReadStandard(entry, cancellationToken), cancellationToken);

    public static AnimatorControllerView ReadStandard(AssetEntry entry, CancellationToken cancellationToken = default)
        => ReadEntry(entry, null, cancellationToken);

    public static AnimatorControllerView ReadWithOptions(AssetEntry entry, AnimatorControllerReadOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        return ReadEntry(entry, options, cancellationToken);
    }

    private static AnimatorControllerView ReadEntry(AssetEntry entry, AnimatorControllerReadOptions? options,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (entry.ClassId != (int)ClassId.AnimatorController)
        {
            throw new InvalidDataException($"Object {entry.PathId} is not an AnimatorController.");
        }

        var order = entry.File.Index.Header.Endianess != 0 ? ByteOrder.BigEndian : ByteOrder.LittleEndian;
        var version = UnityVersion.Parse(entry.File.UnityVersion);
        var layout = ApplyOptions(LayoutFor(entry, version), options);
        return ReadObjectCore(
            entry.Open(),
            version,
            entry.File.Index.Header.Version,
            order,
            entry.File.TargetPlatform,
            layout,
            cancellationToken);
    }

    internal static AnimatorControllerView ReadObject(
        IRandomAccessSource source,
        UnityVersion version,
        uint fileVersion,
        ByteOrder order,
        int targetPlatform = 19,
        CancellationToken cancellationToken = default)
        => ReadObjectCore(source, version, fileVersion, order, targetPlatform, LayoutFor(version), cancellationToken);

    internal static AnimatorControllerView ReadObjectWithOptions(IRandomAccessSource source, UnityVersion version,
        uint fileVersion, ByteOrder order, AnimatorControllerReadOptions options, int targetPlatform = 19,
        CancellationToken cancellationToken = default)
        => ReadObjectCore(source, version, fileVersion, order, targetPlatform,
            ApplyOptions(LayoutFor(version), options), cancellationToken);

    private static AnimatorControllerView ReadObjectCore(
        IRandomAccessSource source, UnityVersion version, uint fileVersion, ByteOrder order,
        int targetPlatform, ControllerLayout layout, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        cancellationToken.ThrowIfCancellationRequested();
        var cursor = new SourceCursor(source, 0, source.Length, order,
            bufferSize: (int)Math.Min(source.Length, 1 << 16), cancellationToken: cancellationToken);
        SerializedObjectHeader.SkipEditorExtension(cursor, fileVersion, targetPlatform);

        var name = cursor.ReadAlignedString();
        bool? evaluate = null;
        if (layout.EvaluateTransitionsOnStart)
        {
            evaluate = cursor.ReadBoolean();
            cursor.Align(4);
        }
        var runtimeSize = cursor.ReadUInt32(); // not a serialized byte bound
        var stateEvaluations = new List<bool>();
        var triangles = new List<ControllerBlendTreeTriangleTable>();
        SkipControllerConstant(ref cursor, version, fileVersion, layout,
            stateEvaluations, triangles, cancellationToken);

        // Each array's trailing reserve covers only the fields that must still follow that specific
        // array. Reserving the whole optional tail for every array rejects valid objects.
        var tosCount = cursor.ReadCount(8, 4);
        var tos = new Dictionary<uint, string>(tosCount);
        for (var i = 0; i < tosCount; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var hash = cursor.ReadUInt32();
            tos[hash] = cursor.ReadAlignedString();
        }

        var pptrSize = fileVersion >= 14 ? 12 : 8;
        var afterClips = (layout.BehaviourDescription ? 8 : 0) + (layout.Behaviours ? 4 : 0) +
                         (layout.MultiThreaded ? 4 : 0) + (layout.TailTrailer ? 16 : 0);
        var clipCount = cursor.ReadCount(pptrSize, afterClips);
        var clips = clipCount == 0 ? [] : new PPtr[ArrayCapacity.Length(clipCount)];
        for (var i = 0; i < clipCount; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            clips[i] = PPtr.Read(ref cursor, fileVersion);
        }

        BehaviourRange[] ranges = [];
        uint[] indices = [];
        PPtr[] behaviours = [];
        bool? multiThreaded = null;
        if (layout.BehaviourDescription)
        {
            var rangeCount = cursor.ReadCount(16, 4 + (layout.Behaviours ? 4 : 0) + (layout.MultiThreaded ? 4 : 0));
            ranges = new BehaviourRange[ArrayCapacity.Length(rangeCount)];
            for (var i = 0; i < ranges.Length; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                ranges[i] = new(cursor.ReadUInt32(), cursor.ReadInt32(), cursor.ReadUInt32(), cursor.ReadUInt32());
            }
            var indexCount = cursor.ReadCount(4, (layout.Behaviours ? 4 : 0) + (layout.MultiThreaded ? 4 : 0));
            indices = new uint[ArrayCapacity.Length(indexCount)];
            for (var i = 0; i < indices.Length; i++) indices[i] = cursor.ReadUInt32();
            cursor.Align(4);
            foreach (var range in ranges)
                if (range.StartIndex > (uint)indices.Length || range.Count > (uint)indices.Length - range.StartIndex)
                    throw new InvalidDataException("AnimatorController behaviour range is outside its index table.");
        }
        if (layout.Behaviours)
        {
            var behaviourCount = cursor.ReadCount(pptrSize, layout.MultiThreaded ? 4 : 0);
            behaviours = new PPtr[ArrayCapacity.Length(behaviourCount)];
            for (var i = 0; i < behaviours.Length; i++) behaviours[i] = PPtr.Read(ref cursor, fileVersion);
            cursor.Align(4);
            foreach (var index in indices)
                if (index >= behaviours.Length) throw new InvalidDataException("AnimatorController behaviour index is outside its pointer table.");
        }
        if (layout.MultiThreaded)
        {
            multiThreaded = cursor.ReadBoolean();
            cursor.Align(4);
        }

        // Older tree-less 2023.2 builds append a 16-byte trailer after the clip table (a null PPtr plus an int
        // observed as 1 in every sample). It is not part of the AssetStudio layout but is present
        // in all 19 controllers of the real 2023.2 sample; consume it instead of misreading it.
        if (!layout.BehaviourDescription && !layout.Behaviours && !layout.MultiThreaded &&
            (version.AtLeast(2023, 2) || layout.TailTrailer) && cursor.Remaining == 16)
        {
            cursor.Skip(16);
        }

        IRandomAccessSource? opaqueTail = null;
        if (layout.PreserveOpaqueTail && cursor.Remaining > 0)
            opaqueTail = cursor.ReadSlice(cursor.Remaining, "animator-controller-tail");

        if (cursor.Position != cursor.Length)
        {
            throw new InvalidDataException(
                $"AnimatorController layout consumed {cursor.Position} of {cursor.Length} bytes; " +
                "the object does not match the known AnimatorController layout.");
        }

        return new AnimatorControllerView(name, tos, clips, evaluate, runtimeSize, stateEvaluations.AsReadOnly(),
            ranges, indices, behaviours, multiThreaded, triangles.AsReadOnly(), source, cursor.Position, opaqueTail);
    }

    private static void SkipControllerConstant(
        ref SourceCursor cursor, UnityVersion version, uint fileVersion, ControllerLayout layout,
        List<bool> evaluations, List<ControllerBlendTreeTriangleTable> triangles, CancellationToken cancellationToken)
    {
        var layerCount = cursor.ReadCount(4);
        for (var i = 0; i < layerCount; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            cursor.Skip(8); // m_StateMachineIndex + m_StateMachineMotionSetIndex
            cursor.Skip(version.AtLeast(5, 2) ? 12 : 8); // HumanPoseMask
            SkipSkeletonMask(ref cursor);
            cursor.Skip(4); // m_Binding
            cursor.Skip(4); // m_LayerBlendingMode
            if (version.AtLeast(4, 2))
            {
                cursor.Skip(4); // m_DefaultWeight
            }

            cursor.Skip(1); // m_IKPass
            if (version.AtLeast(4, 2))
            {
                cursor.Skip(1); // m_SyncedLayerAffectsTiming
            }

            cursor.Align(4);
        }

        var stateMachineCount = cursor.ReadCount(16 + (version.Major >= 5 ? 4 : 0) + (layout.StateEvaluateTransitionsOnStart ? 4 : 0));
        for (var i = 0; i < stateMachineCount; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var evaluate = SkipStateMachine(ref cursor, version, fileVersion, layout, triangles, cancellationToken);
            if (evaluate is { } value) evaluations.Add(value);
        }

        SkipValueArrayConstant(ref cursor, version, fileVersion, layout.ValueConstantTypeId);
        SkipValueArray(ref cursor, version, layout.EntityStride);
    }

    private static void SkipSkeletonMask(ref SourceCursor cursor)
    {
        var count = cursor.ReadCount(8);
        cursor.Skip((long)count * 8);
    }

    private static void SkipTransition(
        ref SourceCursor cursor, UnityVersion version, uint fileVersion, ControllerLayout layout,
        CancellationToken cancellationToken)
    {
        var conditionCount = cursor.ReadCount(16);
        cursor.Skip((long)conditionCount * 16);
        cursor.Skip(4); // m_DestinationState
        if (version.Major >= 5)
        {
            cursor.Skip(4); // m_FullPathID
        }

        cursor.Skip(4); // m_ID
        cursor.Skip(4); // m_UserID
        cursor.Skip(4); // m_TransitionDuration
        cursor.Skip(4); // m_TransitionOffset
        if (version.Major >= 5)
        {
            if (layout.TransitionAutoOffset)
            {
                cursor.Skip(8); // m_AutoTransitionOffsetValue / m_AutoTransitionOffsetRatio
            }

            cursor.Skip(4); // m_ExitTime
            if (layout.TransitionAutoOffset)
            {
                cursor.Skip(16); // m_FrameCount / m_TransitionOffsetCount / m_TotalFramesSrc / m_TotalFramesDest
            }

            cursor.Skip(1); // m_HasExitTime
            if (layout.TransitionAutoOffset) cursor.Skip(1); // m_UseFrameCount
            cursor.Skip(1); // m_HasFixedDuration
            if (layout.TransitionAutoOffset) cursor.Skip(1); // m_AutoTransitionOffset
            cursor.Align(4);
            cursor.Skip(4); // m_InterruptionSource
            cursor.Skip(1); // m_OrderedInterruption
        }
        else
        {
            cursor.Skip(1); // m_Atomic
        }

        if (version.AtLeast(4, 5))
        {
            cursor.Skip(1); // m_CanTransitionToSelf
        }

        cursor.Align(4);
    }

    private static void SkipState(
        ref SourceCursor cursor, UnityVersion version, uint fileVersion, ControllerLayout layout,
        List<ControllerBlendTreeTriangleTable> triangles, CancellationToken cancellationToken)
    {
        var transitionCount = cursor.ReadCount(4);
        for (var i = 0; i < transitionCount; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            SkipTransition(ref cursor, version, fileVersion, layout, cancellationToken);
        }

        SkipInt32Array(ref cursor); // m_BlendTreeConstantIndexArray
        if (!version.AtLeast(5, 2))
        {
            var leafCount = cursor.ReadCount(8);
            for (var i = 0; i < leafCount; i++)
            {
                SkipUInt32Array(ref cursor); // m_IDArray
                cursor.Skip(4); // m_IndexOffset
            }
        }

        var blendCount = cursor.ReadCount(4);
        for (var i = 0; i < blendCount; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            SkipBlendTreeConstant(ref cursor, version, layout, triangles, cancellationToken);
        }

        cursor.Skip(4); // m_NameID
        if (version.AtLeast(4, 3))
        {
            cursor.Skip(4); // m_PathID
        }

        if (version.Major >= 5)
        {
            cursor.Skip(4); // m_FullPathID
        }

        cursor.Skip(4); // m_TagID
        if (version.AtLeast(5, 1))
        {
            cursor.Skip(12); // m_SpeedParamID + m_MirrorParamID + m_CycleOffsetParamID
        }

        if (version.AtLeast(2017, 2))
        {
            cursor.Skip(4); // m_TimeParamID
        }

        cursor.Skip(4); // m_Speed
        if (version.AtLeast(4, 1))
        {
            cursor.Skip(4); // m_CycleOffset
        }

        cursor.Skip(1); // m_IKOnFeet
        if (version.Major >= 5)
        {
            cursor.Skip(1); // m_WriteDefaultValues
        }

        cursor.Skip(1); // m_Loop
        if (version.AtLeast(4, 1))
        {
            cursor.Skip(1); // m_Mirror
        }

        cursor.Align(4);
    }

    private static bool? SkipStateMachine(
        ref SourceCursor cursor, UnityVersion version, uint fileVersion, ControllerLayout layout,
        List<ControllerBlendTreeTriangleTable> triangles, CancellationToken cancellationToken)
    {
        var stateCount = cursor.ReadCount(4);
        for (var i = 0; i < stateCount; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            SkipState(ref cursor, version, fileVersion, layout, triangles, cancellationToken);
        }

        var anyStateCount = cursor.ReadCount(4);
        for (var i = 0; i < anyStateCount; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            SkipTransition(ref cursor, version, fileVersion, layout, cancellationToken);
        }

        if (version.Major >= 5)
        {
            var selectorCount = cursor.ReadCount(4);
            for (var i = 0; i < selectorCount; i++)
            {
                var selectorTransitionCount = cursor.ReadCount(4);
                for (var j = 0; j < selectorTransitionCount; j++)
                {
                    cursor.Skip(4); // m_Destination
                    var conditionCount = cursor.ReadCount(16);
                    cursor.Skip((long)conditionCount * 16);
                }

                cursor.Skip(4); // m_FullPathID
                cursor.Skip(1); // m_isEntry
                cursor.Align(4);
            }
        }

        cursor.Skip(4); // m_DefaultState
        cursor.Skip(4); // m_MotionSetCount
        if (!layout.StateEvaluateTransitionsOnStart) return null;
        var evaluate = cursor.ReadBoolean();
        cursor.Align(4);
        return evaluate;
    }

    private static void SkipBlendTreeConstant(
        ref SourceCursor cursor, UnityVersion version, ControllerLayout layout,
        List<ControllerBlendTreeTriangleTable> triangles, CancellationToken cancellationToken)
    {
        var nodeCount = cursor.ReadCount(4);
        for (var i = 0; i < nodeCount; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (version.AtLeast(4, 1))
            {
                cursor.Skip(4); // m_BlendType
            }

            cursor.Skip(4); // m_BlendEventID
            if (version.AtLeast(4, 1))
            {
                cursor.Skip(4); // m_BlendEventYID
            }

            SkipUInt32Array(ref cursor); // m_ChildIndices
            if (!version.AtLeast(4, 1))
            {
                SkipSingleArray(ref cursor); // m_ChildThresholdArray
            }

            if (version.AtLeast(4, 1))
            {
                SkipSingleArray(ref cursor); // m_Blend1dData
                SkipBlend2dData(ref cursor);
            }

            if (version.Major >= 5)
            {
                SkipUInt32Array(ref cursor); // m_ChildBlendEventIDArray
                cursor.Skip(1); // m_NormalizedBlendValues
                cursor.Align(4);
            }

            if (layout.BlendTreeTriangles)
            {
                // Physical order verified against the cited reference and the exact object:
                // BlendDirectData -> triangle count/96-byte elements -> ClipID/duration/cycle/mirror.
                var countOffset = cursor.Position;
                var tail = 8 + (version.Major == 4 && version.Minor >= 5 ? 4 : 0) + (version.AtLeast(4, 1) ? 8 : 0);
                var count = cursor.ReadCount(96, tail);
                triangles.Add(new(countOffset, count, cursor.ReadSlice(checked((long)count * 96))));
            }

            cursor.Skip(4); // m_ClipID
            if (version.Major == 4 && version.Minor >= 5)
            {
                cursor.Skip(4); // m_ClipIndex
            }

            cursor.Skip(4); // m_Duration
            if (version.AtLeast(4, 1))
            {
                cursor.Skip(4); // m_CycleOffset
                cursor.Skip(1); // m_Mirror
                cursor.Align(4);
            }
        }

        if (!version.AtLeast(4, 5))
        {
            SkipValueArrayConstant(ref cursor, version, 0, layout.ValueConstantTypeId);
        }
    }

    private static void SkipBlend2dData(ref SourceCursor cursor)
    {
        SkipVector2Array(ref cursor);
        SkipSingleArray(ref cursor);
        SkipVector2Array(ref cursor);
        SkipSingleArray(ref cursor);
        var neighborCount = cursor.ReadCount(4);
        for (var i = 0; i < neighborCount; i++)
        {
            SkipUInt32Array(ref cursor);
        }
    }

    private static void SkipValueArrayConstant(
        ref SourceCursor cursor, UnityVersion version, uint fileVersion, bool valueConstantTypeId)
    {
        var hasTypeId = !version.AtLeast(5, 5) || valueConstantTypeId;
        var count = cursor.ReadCount(4);
        var stride = hasTypeId ? 16 : 12;
        cursor.ValidateCount(count, stride);
        for (var i = 0; i < count; i++)
        {
            cursor.Skip(4); // m_ID
            if (hasTypeId)
            {
                cursor.Skip(4); // m_TypeID
            }

            cursor.Skip(8); // m_Type + m_Index
        }
    }

    private static void SkipValueArray(ref SourceCursor cursor, UnityVersion version, int entityStride)
    {
        if (!version.AtLeast(5, 5))
        {
            SkipBooleanArray(ref cursor);
            SkipInt32Array(ref cursor);
            SkipSingleArray(ref cursor);
        }

        if (!version.AtLeast(4, 3))
        {
            SkipVector4Array(ref cursor);
        }
        else
        {
            SkipVector3Array(ref cursor);
            SkipVector4Array(ref cursor);
            SkipVector3Array(ref cursor);
            if (version.AtLeast(5, 5))
            {
                SkipSingleArray(ref cursor);
                SkipInt32Array(ref cursor);
                SkipBooleanArray(ref cursor);
                if (entityStride != 0)
                {
                    var count = cursor.ReadCount(entityStride);
                    cursor.Skip((long)count * entityStride); // declared m_EntityIdValues width, not inferred from the element count
                }
            }
        }
    }

    private static void SkipBooleanArray(ref SourceCursor cursor)
    {
        var count = cursor.ReadCount(1);
        cursor.Skip(count);
        cursor.Align(4);
    }

    private static void SkipUInt32Array(ref SourceCursor cursor)
    {
        var count = cursor.ReadCount(4);
        cursor.Skip((long)count * 4);
    }

    private static void SkipInt32Array(ref SourceCursor cursor) => SkipUInt32Array(ref cursor);

    private static void SkipSingleArray(ref SourceCursor cursor)
    {
        var count = cursor.ReadCount(4);
        cursor.Skip((long)count * 4);
    }

    private static void SkipVector2Array(ref SourceCursor cursor)
    {
        var count = cursor.ReadCount(8);
        cursor.Skip((long)count * 8);
    }

    private static void SkipVector3Array(ref SourceCursor cursor)
    {
        var count = cursor.ReadCount(12);
        cursor.Skip((long)count * 12);
    }

    private static void SkipVector4Array(ref SourceCursor cursor)
    {
        var count = cursor.ReadCount(16);
        cursor.Skip((long)count * 16);
    }
}
