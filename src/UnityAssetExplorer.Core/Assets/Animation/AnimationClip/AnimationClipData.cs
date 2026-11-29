using System.Numerics;
using UnityAssetExplorer.Core.Assets.Common;
using UnityAssetExplorer.Core.IO;
using UnityAssetExplorer.Core.IO.Buffers;
using UnityAssetExplorer.Core.Plugins;

namespace UnityAssetExplorer.Core.Assets.Animation.AnimationClip;

public enum AnimationCurveKind { Position, Rotation, Scale, Euler, Float }

/// <summary>Value-type keyframes avoid five small array allocations for every sample.</summary>
public readonly record struct AnimationCurveKey(
    float Time, Vector4 Value, Vector4 InSlope, Vector4 OutSlope,
    int WeightedMode = 0, Vector4 InWeight = default, Vector4 OutWeight = default)
{
    public static Vector4 DefaultWeight => new(1f / 3f);
}

/// <summary>Unbound curve identity. Hashes are resolved per Animator, never by mutating the clip.</summary>
public sealed record AnimationCurveData
{
    public required AnimationCurveKind Kind { get; init; }
    public string? Path { get; init; }
    public uint PathHash { get; init; }
    public string? Property { get; init; }
    public uint Attribute { get; init; }
    public int Component { get; init; } = -1;
    public int ClassId { get; init; } = 4;
    public PPtr Script { get; init; }
    public byte CustomType { get; init; }
    public bool IsIntCurve { get; init; }
    public int Flags { get; init; }
    public int PreInfinity { get; init; } = 2;
    public int PostInfinity { get; init; } = 2;
    public int RotationOrder { get; init; } = 4;
    public bool LinearSamples { get; init; }
    internal UnityVersion Version { get; init; }
    public required IReadOnlyList<AnimationCurveKey> Keys { get; init; }
    public int Dimension => Kind == AnimationCurveKind.Float ? 1 : Kind == AnimationCurveKind.Rotation ? 4 : 3;
}

public readonly record struct AnimationClipBinding(
    uint Path, uint Attribute, PPtr Script, int TypeId, byte CustomType, bool IsPPtrCurve, bool IsIntCurve,
    byte? SerializeReferenceCurve = null, ushort? MetaData = null)
{
    public bool IsSerializeReferenceCurve => SerializeReferenceCurve is > 0;
    public int Dimension => IsSerializeReferenceCurve
        ? throw new NotSupportedException("SerializeReference animation binding resolution is not implemented; its source flag and metadata are preserved, not treated as a playable scalar curve.")
        : TypeId == 4 && Attribute is 1 or 3 or 4 ? 3 : TypeId == 4 && Attribute == 2 ? 4 : 1;
}

public readonly record struct AnimationPPtrKey(float Time, PPtr Value);

/// <summary>
/// An explicitly selected clip layout's inline encoded payload plus its own binding/range table.
/// The bytes are borrowed and opaque; decoding remains a separate operation.
/// </summary>
public sealed record AnimationInlineEncodedTail(
    IRandomAccessSource Data, IReadOnlyList<AnimationClipBinding> Bindings, float RangeStart, float RangeEnd);

public sealed record AnimationPPtrCurve(
    string? Path, uint PathHash, string? Property, uint Attribute, int ClassId, PPtr Script,
    byte CustomType, int Flags, IReadOnlyList<AnimationPPtrKey> Keys);

public sealed record AnimationClipEvent(
    float Time, string FunctionName, string Data, PPtr ObjectReference,
    float FloatParameter, int IntParameter, int MessageOptions);

/// <summary>
/// Raw transform/root/float ACL tracks serialized after an animation clip's bindings. The
/// slices and auxiliary tables are retained as declared; decoding is a separate explicit step.
/// </summary>
public sealed record AnimationAclCompressedBuffer(
    IRandomAccessSource TransformTracks, IRandomAccessSource RootMotionTracks, IRandomAccessSource FloatTracks,
    IRandomAccessSource TransformSubTrackMasks, IRandomAccessSource TransformSubTrackConstantMasks,
    ushort OutputTrackCount, ushort RootPosIndex, ushort RootRotIndex, ushort RootScaleIndex,
    ushort RootTrackCount, ushort FloatCurveCount,
    IReadOnlyList<ushort> DefaultIndices, IReadOnlyList<ushort> ConstantIndices, IReadOnlyList<float> ConstantValues)
{
    public bool HasEncodedTracks => TransformTracks.Length != 0 || FloatTracks.Length != 0;
}

public sealed record AnimationClipSettings
{
    public float StartTime { get; init; }
    public float StopTime { get; init; }
    public float OrientationOffsetY { get; init; }
    public float Level { get; init; }
    public float CycleOffset { get; init; }
    public bool LoopTime { get; init; }
    public bool LoopBlend { get; init; }
    public bool LoopBlendOrientation { get; init; }
    public bool LoopBlendPositionY { get; init; }
    public bool LoopBlendPositionXZ { get; init; }
    public bool KeepOriginalOrientation { get; init; }
    public bool KeepOriginalPositionY { get; init; }
    public bool KeepOriginalPositionXZ { get; init; }
    public bool HeightFromFeet { get; init; }
    public bool Mirror { get; init; }
}

/// <summary>
/// A serialized <c>QuantizedClip</c>: frame/curve counts, sampling window and the retained quantized
/// payload. The payload's per-curve packing is not decoded; ordinary streamed/dense/constant blocks
/// remain the decoded source when they carry the clip's curves.
/// </summary>
public sealed record QuantizedClipData(
    uint FrameCount, uint CurveCount, float SampleRate, float BeginTime,
    uint NumStatic, uint NumDynamic, IRandomAccessSource Data)
{
    /// <summary>The clip has quantized samples but no decoded source for its bindings.</summary>
    public bool HasSamples => FrameCount > 0 && Data.Length > 0;

    public static NotSupportedException DecoderUnavailable()
        => new("AnimationClip quantized clip samples are not decoded. " +
               "The complete quantized payload and clip bindings are retained; no empty or raw ANIM is produced.");
}

/// <summary>Only raw clip blocks are sliced; decoding is a separate, explicitly requested operation.</summary>
public sealed record AnimationMuscleData(
    IRandomAccessSource Streamed, long StreamedCurveCount,
    int DenseFrameCount, uint DenseCurveCount, float DenseSampleRate, float DenseBeginTime,
    IRandomAccessSource DenseSamples, IRandomAccessSource ConstantSamples,
    AnimationClipSettings Settings, ByteOrder Order = ByteOrder.LittleEndian,
    uint DiscreteStreamedCurveCount = 0)
{
    public AclAnimationData? Acl { get; init; }
    public RelativeAnimationMuscleData? RelativeLayout { get; init; }

    /// <summary>Raw compressed transform/root/float tracks that follow the binding table.</summary>
    public AnimationAclCompressedBuffer? AclCompressedBuffer { get; init; }

    /// <summary>A serialized quantized clip representation; never decoded here.</summary>
    public QuantizedClipData? QuantizedClip { get; init; }

    /// <summary>The serialized alternate dense value width in bits; zero means no packed alternate buffer.</summary>
    public int AlternateDenseType { get; init; }
    /// <summary>Declared alternate dense byte buffer length, retained as a physical fact.</summary>
    public long AlternateDenseEncodedBytes { get; init; }
    /// <summary>True when <see cref="AlternateDenseType"/> values were expanded into <see cref="DenseSamples"/>.</summary>
    public bool AlternateDenseDecoded { get; init; }
    /// <summary>The original alternate dense byte buffer; plugins may expose it under a private name.</summary>
    public IRandomAccessSource? AlternateDenseData { get; init; }
}

public sealed class AnimationClipData
{
    public required string Name { get; init; }
    public bool Legacy { get; init; }
    public bool Compressed { get; init; }
    public bool UseHighQualityCurve { get; init; }
    public float SampleRate { get; init; }
    public int WrapMode { get; init; }
    public Vector3 BoundsCenter { get; init; }
    public Vector3 BoundsExtent { get; init; }
    public bool HasGenericRootTransform { get; init; }
    public bool HasMotionFloatCurves { get; init; }
    public IReadOnlyList<AnimationCurveData> Curves { get; init; } = [];
    public IReadOnlyList<AnimationPPtrCurve> PPtrCurves { get; init; } = [];
    public IReadOnlyList<AnimationClipBinding> Bindings { get; init; } = [];
    public IReadOnlyList<PPtr> PPtrCurveMapping { get; init; } = [];
    public IReadOnlyList<PackedRotationCurve> CompressedRotations { get; init; } = [];
    public IReadOnlyList<AnimationClipEvent> Events { get; init; } = [];
    public AnimationMuscleData? Muscle { get; init; }
    /// <summary>An alternate layout's inline encoded clip data and its own binding/range table.</summary>
    public AnimationInlineEncodedTail? InlineEncodedTail { get; init; }
    /// <summary>The original size/encoding marker; a standard runtime size must never be used as a serialized bound.</summary>
    public uint? MuscleSizeMarker { get; init; }
    public AnimationClipStreamingData? StreamData { get; init; }
    /// <summary>A serialized quantized clip representation; retained but not decoded.</summary>
    public QuantizedClipData? QuantizedClip { get; init; }
    /// <summary>Encoded animation data requires a decoder; external bulk is never silently ignored as an empty Clip.</summary>
    public bool HasEncodedAnimation => Muscle?.Acl?.HasEncodedData == true ||
        Muscle?.AclCompressedBuffer?.HasEncodedTracks == true || StreamData is { Size: > 0 } ||
        Muscle is { QuantizedClip: { HasSamples: true } } quantizedMuscle &&
        quantizedMuscle.StreamedCurveCount == 0 && quantizedMuscle.DenseCurveCount == 0 &&
        quantizedMuscle.ConstantSamples.Length == 0;
    /// <summary>Explicitly declared, uninterpreted trailer bytes; borrowed, complete and not an ANIM curve.</summary>
    public IRandomAccessSource? OpaqueTrailer { get; init; }
    public bool HasPreservedSerializedMetadata => OpaqueTrailer is not null || Muscle?.RelativeLayout is not null ||
        InlineEncodedTail is not null || Muscle?.QuantizedClip is { HasSamples: true };
    public AnimationClipSettings Settings => Muscle?.Settings ?? new() { StopTime = Duration };
    /// <summary>Plugin-owned private fields; Core consumers never inspect this bag.</summary>
    public AssetExtensionBag Extensions { get; } = new();
    internal UnityVersion Version { get; init; }
    public IRandomAccessSource? OriginalSource { get; init; }
    public long SerializedBytesConsumed { get; init; }
    private float? _duration;

    public float Duration
    {
        get
        {
            // Curves are immutable after the reader returns, so the scan runs once per clip.
            if (_duration is { } cached) return cached;
            var end = Muscle?.Settings.StopTime ?? 0;
            foreach (var curve in Curves)
                if (curve.Keys.Count > 0) end = Math.Max(end, curve.Keys[^1].Time);
            foreach (var curve in PPtrCurves)
                if (curve.Keys.Count > 0) end = Math.Max(end, curve.Keys[^1].Time);
            _duration = end;
            return end;
        }
    }
}

/// <summary>Normalized curves, shared by GLB and ANIM without modifying parsed source data.</summary>
public sealed record DecodedAnimationClip(
    AnimationClipData Source, IReadOnlyList<AnimationCurveData> Curves,
    IReadOnlyList<AnimationPPtrCurve> PPtrCurves)
{
    /// <summary>True only after every encoded channel has been decoded and validated; original encoded sources remain retained.</summary>
    public bool EncodedCurvesDecoded { get; init; }
}
