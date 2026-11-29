// Standard layout: AnimeStudio/AssetStudio (MIT). See THIRD-PARTY-NOTICES.md.
using System.Buffers.Binary;
using UnityAssetExplorer.Core.Assets.Common;
using UnityAssetExplorer.Core.IO;
using UnityAssetExplorer.Core.IO.Buffers;

namespace UnityAssetExplorer.Core.Assets.Animation.AnimationClip;

internal static class AnimationMuscleReader
{
    public static AnimationMuscleData Read(SourceCursor cursor, IRandomAccessSource source, UnityVersion version,
        bool hasQuantizedClip = false, bool hasPredictClip = false,
        bool hasInlineAcl = false, bool hasAlternateDenseBuffer = false,
        bool hasDenseEncodedClip = false, bool shortIndexArray = false,
        bool hasSplitAcl = false, bool hasReducedDeltaValue = false,
        bool hasMhyInlineAcl = false,
        CancellationToken cancellationToken = default)
    {
        var xformSize = version.AtLeast(5, 4) ? 40 : 48;
        var vectorSize = version.AtLeast(5, 4) ? 12 : 16;
        cursor.Skip(xformSize + vectorSize + 16); // HumanPose root, lookAt, weight
        var goalStride = xformSize + 8 + (version.Major >= 5 ? vectorSize + 4 : 0);
        var goals = cursor.ReadCount(goalStride);
        cursor.Skip((long)goals * goalStride);
        for (var hand = 0; hand < 2; hand++)
        {
            cursor.Skip(xformSize);
            SkipArray(cursor, 4);
            cursor.Skip(16);
        }
        SkipArray(cursor, 4); // HumanPose m_DoFArray
        if (version.AtLeast(5, 2)) SkipArray(cursor, 12); // m_TDoFArray (float3)
        // m_StartX, m_StopX, m_LeftFootStartX, m_RightFootStartX. Major is the release year
        // (2022, 6000, ...), so "before Unity 5" must be an explicit comparison, not Major < 5.
        cursor.Skip(xformSize * (version.AtLeast(5, 0) ? 4L : 5L));
        cursor.Skip(vectorSize); // m_AverageSpeed
        var streamed = SliceArray(cursor, source, 4); // m_Clip.m_StreamedClip.data
        // Unity 2022.1+ serializes ordinary/discrete counts as two UInt16 fields.
        // Reading their bytes as a single UInt32 turns one integer curve into 65,536 curves.
        uint streamedCount;
        uint discreteCount = 0;
        if (version.AtLeast(2022, 1))
        { streamedCount = cursor.ReadUInt16(); discreteCount = cursor.ReadUInt16(); streamedCount += discreteCount; }
        else streamedCount = cursor.ReadUInt32();
        var frameCount = cursor.ReadInt32();
        var curveCount = cursor.ReadUInt32();
        var rate = cursor.ReadSingle();
        var begin = cursor.ReadSingle();
        if (frameCount < 0 || !float.IsFinite(begin) ||
            (frameCount > 0 && (!float.IsFinite(rate) || rate <= 0)))
            throw new InvalidDataException("Invalid dense animation frame count, time or sample rate.");
        var dense = SliceArray(cursor, source, 4);
        var alternateDenseType = 0;
        long alternateDenseBytes = 0;
        var alternateDenseDecoded = false;
        IRandomAccessSource? alternateDenseData = null;
        if (hasAlternateDenseBuffer)
        {
            // An alternate encoded dense clip may carry an empty float sample array; its values
            // are nibble-packed and must be expanded before channel binding.
            alternateDenseType = cursor.ReadInt32();
            var alternateLength = cursor.ReadCount(1);
            var alternateData = cursor.ReadSlice(alternateLength);
            alternateDenseData = alternateData;
            alternateDenseBytes = alternateLength;
            cursor.Align(4);
            var positionFactor = cursor.ReadSingle();
            var eulerFactor = cursor.ReadSingle();
            var scaleFactor = cursor.ReadSingle();
            var floatFactor = cursor.ReadSingle();
            var positionCurves = cursor.ReadUInt32();
            var rotationCurves = cursor.ReadUInt32();
            var eulerCurves = cursor.ReadUInt32();
            var scaleCurves = cursor.ReadUInt32();
            if (alternateDenseType != 0 && dense.Length == 0)
            {
                dense = DecodeAlternateDense(alternateData, alternateDenseType, frameCount, curveCount,
                    positionFactor, eulerFactor, scaleFactor, floatFactor,
                    positionCurves, rotationCurves, eulerCurves, scaleCurves, cursor.Order,
                    cancellationToken);
                alternateDenseDecoded = true;
            }
        }
        if (!alternateDenseDecoded && checked((long)frameCount * curveCount * 4) != dense.Length)
            throw new InvalidDataException("Dense animation samples do not match frameCount × curveCount.");
        AclAnimationData? denseEncoded = null;
        if (hasDenseEncodedClip)
        {
            // The word count is multiplied by four by the reference protocol; the payload is
            // opaque ACL data, not dense float samples. The declared counts are preserved.
            var wordCount = cursor.ReadInt32();
            if (wordCount < 0)
                throw new InvalidDataException("Dense encoded clip declares a negative word count.");
            var byteCount = checked((long)wordCount * 4);
            var tracks = cursor.ReadSlice(byteCount, "dense-encoded-clip");
            cursor.Align(4);
            var encodedCurveCount = cursor.ReadUInt32();
            var encodedConstCurveCount = cursor.ReadUInt32();
            denseEncoded = new(tracks, encodedCurveCount, source.Slice(cursor.Position, 0),
                encodedConstCurveCount, [], null)
            { Storage = AclAnimationStorage.UniformlySampledClip };
        }
        var constant = version.AtLeast(4, 3) ? SliceArray(cursor, source, 4) : source.Slice(cursor.Position, 0);
        var quantized = hasQuantizedClip ? ReadQuantizedClip(cursor, source) : null;
        if (hasPredictClip) SkipPredictClip(cursor, source);
        if (hasAlternateDenseBuffer) cursor.Skip(4); // m_CompressedCurveCount
        AclAnimationData? acl = denseEncoded;
        if (hasSplitAcl)
        {
            var byteCount = cursor.ReadCount(1);
            var clipData = cursor.ReadSlice(byteCount, "split-acl-clip");
            cursor.Align(4);
            var encodedCurveCount = cursor.ReadUInt32();
            var database = SliceArray(cursor, source, 1);
            IRandomAccessSource transform = clipData.Slice(0, 0);
            IRandomAccessSource scalar = clipData.Slice(0, 0);
            ulong scalarCurveCount = 0;
            if (clipData.Length != 0)
            {
                if (clipData.Length < 4)
                    throw new InvalidDataException("Split ACL clip data is truncated before its transform size.");
                var transformSize = ReadUInt32(clipData, 0, cursor.Order);
                if (transformSize < 32 || transformSize > clipData.Length)
                    throw new InvalidDataException("Split ACL transform size is invalid for its clip data.");
                transform = clipData.Slice(0, transformSize);
                var scalarOffset = (long)((transformSize + 15u) & ~15u);
                if (scalarOffset > clipData.Length)
                    throw new InvalidDataException("Split ACL scalar offset is outside its clip data.");
                if (scalarOffset < clipData.Length)
                {
                    if (clipData.Length - scalarOffset < 4)
                        throw new InvalidDataException("Split ACL scalar header is truncated.");
                    var scalarSize = ReadUInt32(clipData, scalarOffset, cursor.Order);
                    if (scalarSize < 32 || scalarSize > clipData.Length - scalarOffset)
                        throw new InvalidDataException("Split ACL scalar size is invalid for its clip data.");
                    scalar = clipData.Slice(scalarOffset, scalarSize);
                    scalarCurveCount = ReadUInt32(scalar, 16, cursor.Order);
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
            acl = new(transform, encodedCurveCount, database, scalarCurveCount, [], null)
            {
                Storage = AclAnimationStorage.SplitTransformScalarTracks,
                ScalarTracks = scalar,
            };
        }
        else if (hasInlineAcl || hasMhyInlineAcl)
        {
            var tracks = SliceArray(cursor, source, 1);
            cursor.Align(4);
            var count = cursor.ReadUInt32();
            if (tracks.Length == 0 && count != 0)
                throw new InvalidDataException("Inline encoded animation declares channels without encoded data.");
            // This is a different encoded-clip ABI, not the tracks/database envelope. Preserve
            // the complete bytes and explicit storage identity instead of guessing its header.
            cancellationToken.ThrowIfCancellationRequested();
            acl = new(tracks, count, source.Slice(cursor.Position, 0), 0, [], null)
            {
                Storage = hasMhyInlineAcl
                    ? AclAnimationStorage.UniformlySampledMhy
                    : AclAnimationStorage.InlineClip,
            };
        }
        if (!version.AtLeast(2018, 3)) SkipArray(cursor, version.AtLeast(5, 5) ? 12 : 16);
        var start = cursor.ReadSingle();
        var stop = cursor.ReadSingle();
        var orientation = cursor.ReadSingle();
        var level = cursor.ReadSingle();
        var cycle = cursor.ReadSingle();
        cursor.Skip(4); // m_AverageAngularSpeed
        if (!float.IsFinite(start) || !float.IsFinite(stop) || start < 0 || stop < start)
            throw new InvalidDataException("Invalid AnimationClip start/stop time.");
        SkipArray(cursor, shortIndexArray ? 2 : 4); // m_IndexArray
        if (!version.AtLeast(4, 3)) SkipArray(cursor, 4);
        SkipArray(cursor, 8); // ValueDelta
        if (version.AtLeast(5, 3)) SkipArray(cursor, 4); // m_ValueArrayReferencePose (float data)
        var mirror = cursor.ReadBoolean();
        var loop = version.AtLeast(4, 3) && cursor.ReadBoolean();
        var blend = cursor.ReadBoolean();
        var blendOrientation = cursor.ReadBoolean();
        var blendY = cursor.ReadBoolean();
        var blendXZ = cursor.ReadBoolean();
        if (version.AtLeast(5, 5)) cursor.Skip(1); // m_StartAtOrigin
        var keepOrientation = cursor.ReadBoolean();
        var keepY = cursor.ReadBoolean();
        var keepXZ = cursor.ReadBoolean();
        var height = cursor.ReadBoolean();
        if (hasReducedDeltaValue) cursor.Skip(1); // m_ReducedDeltaValue
        cursor.Align(4);
        return new(streamed, streamedCount, frameCount, curveCount, rate, begin, dense, constant, new()
        {
            StartTime = start, StopTime = stop, OrientationOffsetY = orientation, Level = level,
            CycleOffset = cycle, Mirror = mirror, LoopTime = loop, LoopBlend = blend,
            LoopBlendOrientation = blendOrientation, LoopBlendPositionY = blendY, LoopBlendPositionXZ = blendXZ,
            KeepOriginalOrientation = keepOrientation, KeepOriginalPositionY = keepY,
            KeepOriginalPositionXZ = keepXZ, HeightFromFeet = height,
        }, cursor.Order, discreteCount)
        {
            Acl = acl, QuantizedClip = quantized, AlternateDenseType = alternateDenseType,
            AlternateDenseEncodedBytes = alternateDenseBytes, AlternateDenseDecoded = alternateDenseDecoded,
            AlternateDenseData = alternateDenseData,
        };
    }

    /// <summary>
    /// Expands a nibble-packed alternate dense buffer into the float samples the channel binder
    /// expects. Each value uses <c>type >> 2</c> nibbles; the value 0 means -1, not the midpoint.
    /// </summary>
    private static MemorySource DecodeAlternateDense(
        IRandomAccessSource data, int type, int frameCount, uint curveCount,
        float positionFactor, float eulerFactor, float scaleFactor, float floatFactor,
        uint positionCurves, uint rotationCurves, uint eulerCurves, uint scaleCurves,
        ByteOrder order, CancellationToken cancellationToken)
    {
        if (type is <= 0 or > 30)
            throw new InvalidDataException($"Alternate dense value width {type} is not representable.");
        var nibbles = type >> 2;
        if (nibbles == 0)
            throw new InvalidDataException("Alternate dense value width does not cover a nibble.");
        var factor = (float)((1L << type) - 1);
        var grouped = (ulong)positionCurves + rotationCurves + eulerCurves + scaleCurves;
        if (grouped > curveCount)
            throw new InvalidDataException("Alternate dense curve groups exceed the dense curve count.");
        var floatCurves = curveCount - (uint)grouped;
        var sampleCount = checked((long)frameCount * curveCount);
        if (sampleCount > int.MaxValue / 4L)
            throw new InvalidDataException(
                $"Alternate dense sample count {sampleCount} exceeds the addressable float array limit.");
        var requiredNibbles = checked(sampleCount * nibbles);
        if (requiredNibbles > checked((long)data.Length * 2))
            throw new InvalidDataException(
                $"Alternate dense stream holds {data.Length} bytes but {requiredNibbles} nibbles are required.");
        var output = new byte[checked((int)sampleCount * 4)];
        var cursor = new SourceCursor(data, 0, data.Length, order,
            bufferSize: (int)Math.Min(data.Length, 32768), cancellationToken: cancellationToken);
        var reader = new NibbleValueReader(cursor);
        Span<uint> counts = stackalloc uint[5] { positionCurves, rotationCurves, eulerCurves, scaleCurves, floatCurves };
        Span<float> scales = stackalloc float[5] { positionFactor, 1f, eulerFactor, scaleFactor, floatFactor };
        var write = 0;
        for (var frame = 0; frame < frameCount; frame++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            for (var group = 0; group < counts.Length; group++)
            {
                for (var i = 0u; i < counts[group]; i++)
                {
                    var value = reader.ReadValue(nibbles, factor, scales[group]);
                    var destination = output.AsSpan(write, 4);
                    if (order == ByteOrder.LittleEndian)
                        BinaryPrimitives.WriteSingleLittleEndian(destination, value);
                    else
                        BinaryPrimitives.WriteSingleBigEndian(destination, value);
                    write += 4;
                }
            }
        }
        return new MemorySource(output, output.Length, "alternate-dense-samples");
    }

    /// <summary>
    /// Reads a serialized <c>QuantizedClip</c>: eleven UInt32 timing/offset fields, an aligned byte
    /// array with the per-curve quantized payload. The payload's packing is retained verbatim; it is
    /// not decoded as ordinary samples.
    /// </summary>
    private static QuantizedClipData ReadQuantizedClip(SourceCursor cursor, IRandomAccessSource source)
    {
        var frameCount = cursor.ReadUInt32();
        var curveCount = cursor.ReadUInt32();
        var sampleRate = cursor.ReadSingle();
        var beginTime = cursor.ReadSingle();
        var numStatic = cursor.ReadUInt32();
        var numDynamic = cursor.ReadUInt32();
        cursor.Skip(4 * 5); // type/indices/static offsets, frame size, dynamic offset
        cursor.Align(4);
        var data = SliceArray(cursor, source, 1); // m_Data
        cursor.Align(4);
        return new(frameCount, curveCount, sampleRate, beginTime, numStatic, numDynamic, data);
    }

    /// <summary>
    /// Consumes a serialized <c>PredictClip</c>: thirteen UInt32 timing/offset fields, an aligned
    /// value offset, then an aligned byte array. Consumed as opaque data for the same reason.
    /// </summary>
    private static void SkipPredictClip(SourceCursor cursor, IRandomAccessSource source)
    {
        cursor.Skip(4 * 13); // counts/rate/begin plus seven runtime offsets
        cursor.Skip(4); // m_ValueOffset
        cursor.Align(4);
        SliceArray(cursor, source, 1); // m_Data
        cursor.Align(4);
    }

    private static uint ReadUInt32(IRandomAccessSource source, long offset, ByteOrder order)
    {
        Span<byte> bytes = stackalloc byte[4];
        source.ReadExactly(offset, bytes);
        return order == ByteOrder.LittleEndian
            ? BinaryPrimitives.ReadUInt32LittleEndian(bytes)
            : BinaryPrimitives.ReadUInt32BigEndian(bytes);
    }

    private static IRandomAccessSource SliceArray(SourceCursor cursor, IRandomAccessSource source, int stride)
    {
        var count = cursor.ReadCount(stride);
        var length = (long)count * stride;
        var slice = source.Slice(cursor.Position, length);
        cursor.Skip(length);
        return slice;
    }
    private static void SkipArray(SourceCursor cursor, int stride)
    {
        var count = cursor.ReadCount(stride);
        cursor.Skip((long)count * stride);
    }

    private ref struct NibbleValueReader
    {
        private readonly SourceCursor _cursor;
        private byte _loaded;
        private bool _hasHigh;

        public NibbleValueReader(SourceCursor cursor)
        {
            _cursor = cursor;
            _loaded = 0;
            _hasHigh = false;
        }

        public byte ReadNibble()
        {
            if (_hasHigh)
            {
                _hasHigh = false;
                return (byte)(_loaded & 0xF);
            }

            _loaded = _cursor.ReadByte();
            _hasHigh = true;
            return (byte)(_loaded >> 4);
        }

        public float ReadValue(int nibbles, float factor, float scale)
        {
            Span<byte> buffer = stackalloc byte[8];
            buffer.Clear();
            for (var i = 0; i < nibbles; i++)
            {
                var nibble = ReadNibble();
                if ((i & 1) == 0) buffer[i >> 1] = (byte)(nibble << 4);
                else buffer[i >> 1] |= nibble;
            }

            var raw = BinaryPrimitives.ReadUInt64LittleEndian(buffer);
            var curve = raw != 0 ? ((raw / factor) - 0.5f) * 2f : -1f;
            return curve * scale;
        }
    }
}
