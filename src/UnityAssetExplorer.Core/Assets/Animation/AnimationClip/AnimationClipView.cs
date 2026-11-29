// Standard layout: AnimeStudio/AssetStudio (MIT). See THIRD-PARTY-NOTICES.md.
using System.Numerics;
using UnityAssetExplorer.Core.Assets.Common;
using UnityAssetExplorer.Core.Formats.SerializedFile;
using UnityAssetExplorer.Core.IO;
using UnityAssetExplorer.Core.IO.Buffers;
using UnityAssetExplorer.Core.Plugins;
using UnityAssetExplorer.Core.Session;

namespace UnityAssetExplorer.Core.Assets.Animation.AnimationClip;

/// <summary>Reads the clip once. Streamed/dense/constant blocks remain source slices until decoded.</summary>
public static class AnimationClipView
{
    public static AnimationClipData Read(AssetEntry entry, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return AssetReadDispatcher.Read(entry, () => ReadStandard(entry, cancellationToken), cancellationToken);
    }

    /// <summary>Standard layout only; plugins call this with their own explicit layout facts.</summary>
    public static AnimationClipData ReadStandard(AssetEntry entry, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return ReadStandard(entry, entry.Hints, cancellationToken);
    }

    /// <summary>Reads the standard Unity AnimationClip body with caller-supplied layout facts.</summary>
    public static AnimationClipData ReadStandard(AssetEntry entry, AssetHints hints,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (entry.ClassId != (int)ClassId.AnimationClip)
            throw new InvalidDataException($"Object {entry.PathId} is not an AnimationClip.");
        var version = UnityVersion.Parse(entry.File.UnityVersion);
        return ReadObjectCore(entry.Open(), version,
            entry.File.Index.Header.Version,
            entry.File.Index.Header.Endianess == 0 ? ByteOrder.LittleEndian : ByteOrder.BigEndian,
            entry.File.TargetPlatform,
            entry.HasTypeTree ? entry.HasTypeField("isIntCurve") : version.AtLeast(2022, 1),
            entry.HasTypeTree ? entry.HasTypeField("isSerializeReferenceCurve") : version.AtLeast(6000, 5),
            entry.HasTypeTree ? entry.HasTypeField("metaData") : version.AtLeast(6000, 5),
            entry.HasTypeTree
                ? entry.HasTypeField("m_QuantizedClip")
                : hints.GetBool(AnimationClipLayoutHints.HasQuantizedClip),
            entry.HasTypeTree
                ? entry.HasTypeField("m_PredictClip")
                : hints.GetBool(AnimationClipLayoutHints.HasPredictClip),
            hints, entry.File.ResolveExternal, cancellationToken);
    }

    internal static AnimationClipData ReadObject(
        IRandomAccessSource source, UnityVersion version, uint fileVersion, ByteOrder order,
        int targetPlatform = 19, CancellationToken cancellationToken = default)
        => ReadObjectCore(source, version, fileVersion, order, targetPlatform,
            version.AtLeast(2022, 1), version.AtLeast(6000, 5), version.AtLeast(6000, 5), false, false,
            AssetHints.Empty, null, cancellationToken);

    internal static AnimationClipData ReadObject(
        IRandomAccessSource source, UnityVersion version, uint fileVersion, ByteOrder order, AssetHints hints,
        int targetPlatform = 19, CancellationToken cancellationToken = default)
        => ReadObjectCore(source, version, fileVersion, order, targetPlatform,
            version.AtLeast(2022, 1), version.AtLeast(6000, 5), version.AtLeast(6000, 5), false, false,
            hints, null, cancellationToken);

    private static AnimationClipData ReadObjectCore(
        IRandomAccessSource source, UnityVersion version, uint fileVersion, ByteOrder order,
        int targetPlatform, bool hasIntCurve, bool hasSerializeReferenceCurve, bool hasBindingMetadata,
        bool hasQuantizedClip, bool hasPredictClip,
        AssetHints hints, Func<string, IRandomAccessSource?>? resolveExternal, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        cancellationToken.ThrowIfCancellationRequested();
        if (version.Major == 4 && !version.AtLeast(4, 3))
            throw new NotSupportedException("AnimationClip 4.0–4.2 binding layout is not implemented.");
        var cursor = new SourceCursor(source, 0, source.Length, order,
            bufferSize: (int)Math.Min(source.Length, 32768), cancellationToken: cancellationToken);
        SerializedObjectHeader.SkipEditorExtension(cursor, fileVersion, targetPlatform);
        var name = cursor.ReadAlignedString();
        var legacy = version.Major >= 5 ? cursor.ReadBoolean() : version.Major < 4 || cursor.ReadInt32() == 1;
        var compressed = cursor.ReadBoolean();
        if (hints.GetBool(AnimationClipLayoutHints.HasTransferCompressed)) cursor.Skip(1); // m_TransferCompressed
        var highQuality = version.AtLeast(4, 3) && cursor.ReadBoolean();
        cursor.Align(4);
        var curves = new List<AnimationCurveData>();
        ReadCurves(cursor, version, fileVersion, AnimationCurveKind.Rotation, curves);
        var rotationCount = cursor.ReadCount(44);
        var packed = new PackedRotationCurve[ArrayCapacity.Length(rotationCount)];
        for (var i = 0; i < packed.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            packed[i] = PackedRotationCurve.Read(cursor);
        }
        if (version.AtLeast(5, 3)) ReadCurves(cursor, version, fileVersion, AnimationCurveKind.Euler, curves);
        ReadCurves(cursor, version, fileVersion, AnimationCurveKind.Position, curves);
        ReadCurves(cursor, version, fileVersion, AnimationCurveKind.Scale, curves);
        ReadCurves(cursor, version, fileVersion, AnimationCurveKind.Float, curves);
        var pptrCurves = new List<AnimationPPtrCurve>();
        if (version.AtLeast(4, 3))
        {
            var count = cursor.ReadCount(16 + (fileVersion >= 14 ? 12 : 8));
            for (var i = 0; i < count; i++) pptrCurves.Add(ReadPPtrCurve(cursor, version, fileVersion));
        }
        var sampleRate = cursor.ReadSingle();
        if (!float.IsFinite(sampleRate) || sampleRate <= 0)
            throw new InvalidDataException("AnimationClip sample rate must be finite and positive.");
        var wrapMode = cursor.ReadInt32();
        if (hints.GetBool(AnimationClipLayoutHints.HasAlternateTypeAfterWrapMode)) cursor.Skip(4); // m_aclType
        var center = version.AtLeast(3, 4) ? ReadVector3(cursor) : default;
        var extent = version.AtLeast(3, 4) ? ReadVector3(cursor) : default;
        AnimationMuscleData? muscle = null;
        uint? muscleMarker = null;
        var relativeMuscle = false;
        var noMuscle = false;
        if (version.Major >= 4)
        {
            // This is a runtime allocation size, NOT the serialized byte count. Zero-size clips
            // still serialize the muscle structure. Never seek by this value or guess its bound.
            muscleMarker = cursor.ReadUInt32();
            if (hints.GetBool(AnimationClipLayoutHints.HasSizeTaggedMuscleClip))
            {
                relativeMuscle = (muscleMarker.Value & 0x80000000) != 0;
                noMuscle = muscleMarker == 0;
            }
            if (relativeMuscle) muscle = RelativeAnimationMuscleReader.Read(cursor, muscleMarker.Value, cancellationToken);
            else if (!noMuscle) muscle = AnimationMuscleReader.Read(cursor, source, version,
                hasQuantizedClip,
                hasPredictClip,
                hints.GetBool(AnimationClipLayoutHints.HasInlineAclClip),
                hints.GetBool(AnimationClipLayoutHints.HasAlternateDenseBuffer),
                hints.GetBool(AnimationClipLayoutHints.HasDenseEncodedClip),
                hints.GetBool(AnimationClipLayoutHints.HasShortIndexArray),
                hints.GetBool(AnimationClipLayoutHints.HasSplitTransformScalarAcl),
                hints.GetBool(AnimationClipLayoutHints.HasReducedDeltaValue),
                hints.GetBool(AnimationClipLayoutHints.HasMhyInlineAclClip), cancellationToken);
        }
        var bindings = new List<AnimationClipBinding>();
        PPtr[] mapping = [];
        AnimationInlineEncodedTail? inlineTail = null;
        if (hints.GetBool(AnimationClipLayoutHints.HasMuscleAclHeader))
        {
            // Plugin-owned ACL header between the muscle clip and the binding table. The fixed
            // fields are consumed so the binding table lines up; the two arrays are skipped
            // verbatim because this build does not decode them.
            cursor.Skip(4 * 5); // m_AclFormatVersion, m_AclFlags, m_AclTrackCount, m_AclSampleCount, m_AclSampleRate
            cursor.Skip(cursor.ReadCount(1)); // m_AclBlob
            cursor.Skip(cursor.ReadCount(1)); // m_AclTrackPathHashes
        }
        if (hints.GetBool(AnimationClipLayoutHints.HasInlineEncodedClipTail))
        {
            var dataCount = cursor.ReadCount(1);
            var data = cursor.ReadSlice(dataCount, "inline-encoded-clip");
            var bindingStride = BindingStride(version, fileVersion, hasIntCurve, hasSerializeReferenceCurve, hasBindingMetadata);
            var inlineBindingCount = cursor.ReadCount(bindingStride, trailingBytes: 8);
            var inlineBindings = new AnimationClipBinding[ArrayCapacity.Length(inlineBindingCount)];
            for (var i = 0; i < inlineBindings.Length; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                inlineBindings[i] = ReadBinding(cursor, version, fileVersion, hasIntCurve,
                    hasSerializeReferenceCurve, hasBindingMetadata);
            }
            var rangeStart = cursor.ReadSingle();
            var rangeEnd = cursor.ReadSingle();
            inlineTail = new(data, inlineBindings, rangeStart, rangeEnd);
        }
        if (version.AtLeast(4, 3))
        {
            var stride = BindingStride(version, fileVersion, hasIntCurve, hasSerializeReferenceCurve, hasBindingMetadata);
            var tail = 4 + (version.AtLeast(2018, 3) ? 4 : 0) + 4; // mapping count, flags, event count
            var count = cursor.ReadCount(stride, tail);
            bindings.Capacity = count;
            for (var i = 0; i < count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                bindings.Add(ReadBinding(cursor, version, fileVersion, hasIntCurve,
                    hasSerializeReferenceCurve, hasBindingMetadata));
            }
            var mappingCount = cursor.ReadCount(fileVersion >= 14 ? 12 : 8);
            mapping = new PPtr[ArrayCapacity.Length(mappingCount)];
            for (var i = 0; i < mapping.Length; i++) mapping[i] = PPtr.Read(ref cursor, fileVersion);
        }
        AnimationAclCompressedBuffer? compressedBuffer = null;
        if (hints.GetBool(AnimationClipLayoutHints.HasAclCompressedBuffer))
        {
            compressedBuffer = ReadAclCompressedBuffer(cursor, cancellationToken);
        }
        else if (hints.GetBool(AnimationClipLayoutHints.HasAuxiliaryCompressedBuffer))
            SkipAuxiliaryCompressedBuffer(cursor);
        var genericRoot = false;
        var motionFloat = false;
        if (version.AtLeast(2018, 3))
        {
            genericRoot = cursor.ReadBoolean();
            motionFloat = cursor.ReadBoolean();
            cursor.Align(4);
        }
        var eventCount = cursor.ReadCount(20 + (fileVersion >= 14 ? 12 : 8));
        var events = new AnimationClipEvent[ArrayCapacity.Length(eventCount)];
        for (var i = 0; i < events.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            events[i] = new(cursor.ReadSingle(), cursor.ReadAlignedString(), cursor.ReadAlignedString(),
                PPtr.Read(ref cursor, fileVersion), cursor.ReadSingle(),
                version.Major >= 3 ? cursor.ReadInt32() : 0, cursor.ReadInt32());
            if (hints.GetBool(AnimationClipLayoutHints.HasEventHashCodeType)) cursor.Skip(4); // m_HashCodeType
        }
        if (hints.GetBool(AnimationClipLayoutHints.HasClipTransitionTail))
        {
            cursor.Skip(2); // m_ClipTag
            cursor.Skip(1); // m_TransitionRotateMode
            cursor.Skip(1); // m_TransitionRotateDirType
            cursor.Align(4);
            cursor.Skip(4); // m_TotalSize
            cursor.Skip(2); // m_TransitionRotateCurveIndex
        }
        if (version.Major >= 2017) cursor.Align(4);
        IRandomAccessSource? opaque = null;
        if (inlineTail is not null)
        {
            var trailerSize = hints.GetInt(AnimationClipLayoutHints.InlineEncodedClipTailOpaqueTrailerSize);
            if (trailerSize < 0)
                throw new InvalidDataException("AnimationClip inline encoded tail trailer size cannot be negative.");
            if (trailerSize > 0) opaque = cursor.ReadSlice(trailerSize, "inline-encoded-clip-trailer");
        }
        AnimationClipStreamingData? stream = null;
        if (relativeMuscle)
        {
            var offset = version.AtLeast(2020) ? cursor.ReadInt64() : cursor.ReadUInt32();
            var size = cursor.ReadUInt32();
            var path = cursor.ReadAlignedString();
            if (offset < 0 || (size > 0 && path.Length == 0))
                throw new InvalidDataException("AnimationClip database bulk has an invalid range or missing source path.");
            stream = new(offset, size, path);
            if (muscle?.Acl?.DatabaseHeader is { } database && !database.IsBulkInline && database.ExternalBulkSize != size)
                throw new InvalidDataException($"ACL database declares {database.ExternalBulkSize} bulk bytes; StreamingInfo declares {size}.");
            if (size > 0 && resolveExternal is not null)
            {
                var external = resolveExternal(path)
                    ?? throw new FileNotFoundException($"AnimationClip database bulk source '{path}' was not found.", path);
                if (offset > external.Length || size > external.Length - offset)
                    throw new InvalidDataException($"AnimationClip database bulk range {offset}+{size} exceeds source '{path}' ({external.Length} bytes).");
                stream = stream with { Source = external.Slice(offset, size) };
            }
        }
        else if (hints.GetBool(AnimationClipLayoutHints.HasStreamingInfo))
        {
            var offset = version.AtLeast(2020) ? cursor.ReadInt64() : cursor.ReadUInt32();
            var size = cursor.ReadUInt32();
            var path = cursor.ReadAlignedString();
            if (offset < 0)
                throw new InvalidDataException("AnimationClip StreamingInfo offset is negative.");
            stream = new(offset, size, path);
            if (size > 0)
            {
                if (path.Length == 0)
                    throw new InvalidDataException("AnimationClip StreamingInfo declares data without a source path.");
                if (resolveExternal is null)
                    throw new InvalidDataException("AnimationClip StreamingInfo data cannot be resolved without an asset file.");
                var external = resolveExternal(path)
                    ?? throw new FileNotFoundException($"AnimationClip streaming source '{path}' was not found.", path);
                if (offset > external.Length || size > external.Length - offset)
                    throw new InvalidDataException($"AnimationClip stream range {offset}+{size} exceeds source '{path}' ({external.Length} bytes).");
                stream = stream with { Source = external.Slice(offset, size) };
            }
        }
        if (noMuscle)
        {
            var size = hints.GetInt(AnimationClipLayoutHints.ZeroMuscleOpaqueTrailerSize);
            if (size < 0) throw new InvalidDataException("AnimationClip opaque trailer size cannot be negative.");
            if (size > 0) opaque = cursor.ReadSlice(size);
        }
        if (cursor.Remaining != 0)
            throw new InvalidDataException($"AnimationClip '{name}' layout consumed {cursor.Position} of {cursor.Length} bytes.");
        if (compressedBuffer is not null && muscle is not null)
            muscle = muscle with { AclCompressedBuffer = compressedBuffer };
        if (hints.GetBool(AnimationClipLayoutHints.HasSizeTaggedMuscleClip) && muscle is not null)
            AnimationCurveDecoder.ValidateChannelShape(bindings, muscle, cancellationToken);
        return new()
        {
            Name = name, Legacy = legacy, Compressed = compressed, UseHighQualityCurve = highQuality,
            SampleRate = sampleRate, WrapMode = wrapMode, BoundsCenter = center, BoundsExtent = extent,
            Curves = curves.AsReadOnly(), CompressedRotations = packed, PPtrCurves = pptrCurves.AsReadOnly(),
            Bindings = bindings.AsReadOnly(), PPtrCurveMapping = mapping, Muscle = muscle, Events = events,
            HasGenericRootTransform = genericRoot, HasMotionFloatCurves = motionFloat,
            MuscleSizeMarker = muscleMarker, StreamData = stream, OpaqueTrailer = opaque,
            InlineEncodedTail = inlineTail, QuantizedClip = muscle?.QuantizedClip,
            OriginalSource = source, Version = version, SerializedBytesConsumed = cursor.Position,
        };
    }


    private static int BindingStride(UnityVersion version, uint fileVersion, bool hasIntCurve,
        bool hasSerializeReferenceCurve, bool hasBindingMetadata)
    {
        var bytes = 8 + (fileVersion >= 14 ? 12 : 8) + (version.AtLeast(5, 6) ? 4 : 2) + 2 +
                    (hasIntCurve ? 1 : 0) + (hasSerializeReferenceCurve ? 1 : 0) + (hasBindingMetadata ? 2 : 0);
        return (bytes + 3) & ~3;
    }

    private static AnimationClipBinding ReadBinding(SourceCursor cursor, UnityVersion version, uint fileVersion,
        bool hasIntCurve, bool hasSerializeReferenceCurve, bool hasBindingMetadata)
    {
        var path = cursor.ReadUInt32();
        var attribute = cursor.ReadUInt32();
        var script = PPtr.Read(ref cursor, fileVersion);
        var type = version.AtLeast(5, 6) ? cursor.ReadInt32() : cursor.ReadUInt16();
        var custom = cursor.ReadByte();
        var isPptr = cursor.ReadBoolean();
        var isInt = hasIntCurve && cursor.ReadBoolean();
        byte? serializeReference = hasSerializeReferenceCurve ? cursor.ReadByte() : null;
        ushort? metadata = hasBindingMetadata ? cursor.ReadUInt16() : null;
        cursor.Align(4);
        return new(path, attribute, script, type, custom, isPptr, isInt, serializeReference, metadata);
    }

    private static AnimationAclCompressedBuffer ReadAclCompressedBuffer(SourceCursor cursor,
        CancellationToken cancellationToken)
    {
        cursor.Skip(4); // Header.Version
        var transform = ReadByteArray(cursor);
        var root = ReadByteArray(cursor);
        var floatTracks = ReadByteArray(cursor);
        var masks = ReadByteArray(cursor);
        var constantMasks = ReadByteArray(cursor);
        var outputTrackCount = cursor.ReadUInt16();
        var rootPosIndex = cursor.ReadUInt16();
        var rootRotIndex = cursor.ReadUInt16();
        var rootScaleIndex = cursor.ReadUInt16();
        var rootTrackCount = cursor.ReadUInt16();
        var floatCurveCount = cursor.ReadUInt16();
        var defaults = ReadUInt16Array(cursor, cancellationToken);
        var constants = ReadUInt16Array(cursor, cancellationToken);
        var constantValues = ReadSingleArray(cursor, cancellationToken);
        return new(transform, root, floatTracks, masks, constantMasks,
            outputTrackCount, rootPosIndex, rootRotIndex, rootScaleIndex, rootTrackCount, floatCurveCount,
            defaults, constants, constantValues);
    }

    private static IRandomAccessSource ReadByteArray(SourceCursor cursor)
    {
        var count = cursor.ReadCount(1);
        var data = cursor.ReadSlice(count);
        cursor.Align(4);
        return data;
    }

    private static ushort[] ReadUInt16Array(SourceCursor cursor, CancellationToken cancellationToken)
    {
        var count = cursor.ReadCount(2);
        var values = new ushort[ArrayCapacity.Length(count)];
        for (var i = 0; i < values.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            values[i] = cursor.ReadUInt16();
        }
        cursor.Align(4);
        return values;
    }

    private static float[] ReadSingleArray(SourceCursor cursor, CancellationToken cancellationToken)
    {
        var count = cursor.ReadCount(4);
        var values = new float[ArrayCapacity.Length(count)];
        for (var i = 0; i < values.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            values[i] = cursor.ReadSingle();
        }
        cursor.Align(4);
        return values;
    }

    private static void SkipAuxiliaryCompressedBuffer(SourceCursor cursor)
    {
        cursor.Skip(4); // version
        for (var i = 0; i < 5; i++)
        {
            var count = cursor.ReadCount(1);
            cursor.Skip(count);
            cursor.Align(4);
        }

        cursor.Skip(12); // output/root track counts and indices
        var defaults = cursor.ReadCount(2);
        cursor.Skip((long)defaults * 2);
        cursor.Align(4);
        var constants = cursor.ReadCount(2);
        cursor.Skip((long)constants * 2);
        cursor.Align(4);
        var values = cursor.ReadCount(4);
        cursor.Skip((long)values * 4);
        cursor.Align(4);
    }

    private static void ReadCurves(
        SourceCursor cursor, UnityVersion version, uint fileVersion, AnimationCurveKind kind,
        List<AnimationCurveData> output)
    {
        var count = cursor.ReadCount(12);
        for (var i = 0; i < count; i++)
        {
            var dimension = kind == AnimationCurveKind.Rotation ? 4 : kind == AnimationCurveKind.Float ? 1 : 3;
            var keyStride = 4 + dimension * 12 + (version.Major >= 2018 ? 4 + dimension * 8 : 0);
            var keyCount = cursor.ReadCount(keyStride, 8);
            var keys = new AnimationCurveKey[ArrayCapacity.Length(keyCount)];
            for (var k = 0; k < keys.Length; k++)
            {
                var time = cursor.ReadSingle();
                var value = ReadVector(cursor, dimension);
                var inSlope = ReadVector(cursor, dimension);
                var outSlope = ReadVector(cursor, dimension);
                var weighted = version.Major >= 2018 ? cursor.ReadInt32() : 0;
                var inWeight = version.Major >= 2018 ? ReadVector(cursor, dimension) : AnimationCurveKey.DefaultWeight;
                var outWeight = version.Major >= 2018 ? ReadVector(cursor, dimension) : AnimationCurveKey.DefaultWeight;
                if (!float.IsFinite(time) || time < 0 || (k > 0 && time <= keys[k - 1].Time))
                    throw new InvalidDataException("Animation key times must be finite, nonnegative and strictly increasing.");
                keys[k] = new(time, value, inSlope, outSlope, weighted, inWeight, outWeight);
            }
            var pre = cursor.ReadInt32();
            var post = cursor.ReadInt32();
            var rotationOrder = version.AtLeast(5, 3) ? cursor.ReadInt32() : 4;
            var property = kind == AnimationCurveKind.Float ? cursor.ReadAlignedString() : null;
            var path = cursor.ReadAlignedString();
            var classId = kind == AnimationCurveKind.Float ? cursor.ReadInt32() : 4;
            var script = kind == AnimationCurveKind.Float ? PPtr.Read(ref cursor, fileVersion) : default;
            var flags = kind == AnimationCurveKind.Float && version.AtLeast(2022, 2) ? cursor.ReadInt32() : 0;
            output.Add(new()
            {
                Kind = kind, Path = path, Property = property, ClassId = classId, Script = script, Flags = flags,
                Attribute = kind switch { AnimationCurveKind.Position => 1, AnimationCurveKind.Rotation => 2,
                    AnimationCurveKind.Scale => 3, AnimationCurveKind.Euler => 4, _ => 0 },
                Keys = keys, PreInfinity = pre, PostInfinity = post, RotationOrder = rotationOrder, Version = version,
            });
        }
    }

    private static AnimationPPtrCurve ReadPPtrCurve(SourceCursor cursor, UnityVersion version, uint fileVersion)
    {
        var count = cursor.ReadCount(4 + (fileVersion >= 14 ? 12 : 8), 12);
        var keys = new AnimationPPtrKey[ArrayCapacity.Length(count)];
        for (var i = 0; i < keys.Length; i++) keys[i] = new(cursor.ReadSingle(), PPtr.Read(ref cursor, fileVersion));
        var property = cursor.ReadAlignedString();
        var path = cursor.ReadAlignedString();
        var type = cursor.ReadInt32();
        var script = PPtr.Read(ref cursor, fileVersion);
        var flags = version.AtLeast(2022, 2) ? cursor.ReadInt32() : 0;
        return new(path, 0, property, 0, type, script, 0, flags, keys);
    }

    internal static Vector3 ReadVector3(SourceCursor cursor)
        => new(cursor.ReadSingle(), cursor.ReadSingle(), cursor.ReadSingle());
    internal static Vector4 ReadVector(SourceCursor cursor, int dimension)
        => new(cursor.ReadSingle(), dimension > 1 ? cursor.ReadSingle() : 0,
            dimension > 2 ? cursor.ReadSingle() : 0, dimension > 3 ? cursor.ReadSingle() : 0);
}
