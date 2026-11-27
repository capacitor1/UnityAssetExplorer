// Relative field order: AnimeStudio/Classes/AnimationClip.cs relative muscle readers (MIT).
// Sized windows, source slices and overlap checks are independently implemented. See THIRD-PARTY-NOTICES.md.
using UnityAssetExplorer.Core.IO;
using UnityAssetExplorer.Core.IO.Buffers;
using System.Collections.ObjectModel;

namespace UnityAssetExplorer.Core.Assets.Animation.AnimationClip;

internal static class RelativeAnimationMuscleReader
{
    // Physical fields, not software quotas: 48-byte XForms, four 96-byte goals, fixed hand/DoF tables.
    private const int HumanPoseSize = 80 + 4 * 96 + 2 * 144 + 55 * 4 + 21 * 16 + 4;
    private const int TransformsAndSpeedSize = 4 * 48 + 16;
    private const int IndexArraySize = 200 * 2;
    private const int ClipHeaderSize = 112;

    public static AnimationMuscleData Read(SourceCursor parent, uint marker, CancellationToken cancellationToken)
    {
        var size = parent.ReadUInt32();
        if (marker != (size | 0x80000000))
            throw new InvalidDataException($"Size-tagged muscle marker and serialized size disagree at 0x{parent.Position - 8:X}.");
        var objectOffset = parent.Position;
        var source = parent.ReadSlice(size);
        var cursor = new SourceCursor(source, 0, source.Length, parent.Order,
            bufferSize: (int)Math.Min(source.Length, 32768), cancellationToken: cancellationToken);
        var human = cursor.ReadSlice(HumanPoseSize);
        var transforms = cursor.ReadSlice(TransformsAndSpeedSize);
        var clipOffset = ReadOffset(cursor);
        var start = cursor.ReadSingle();
        var stop = cursor.ReadSingle();
        var orientation = cursor.ReadSingle();
        var level = cursor.ReadSingle();
        var cycle = cursor.ReadSingle();
        cursor.Skip(4); // Average angular speed is retained in SerializedData.
        if (!float.IsFinite(start) || !float.IsFinite(stop) || start < 0 || stop < start)
            throw new InvalidDataException("Invalid relative AnimationClip start/stop time.");
        var indices = cursor.ReadSlice(IndexArraySize);
        var delta = ReadArray(cursor, source, 8);
        var reference = ReadArray(cursor, source, 4);
        var mirror = cursor.ReadBoolean();
        var loop = cursor.ReadBoolean();
        var blend = cursor.ReadBoolean();
        var orientationBlend = cursor.ReadBoolean();
        var blendY = cursor.ReadBoolean();
        var blendXZ = cursor.ReadBoolean();
        cursor.Skip(1); // StartAtOrigin remains in the serialized muscle header.
        var keepOrientation = cursor.ReadBoolean();
        var keepY = cursor.ReadBoolean();
        var keepXZ = cursor.ReadBoolean();
        var height = cursor.ReadBoolean();
        cursor.Align(4);
        var fixedHeaderEnd = cursor.Position;

        ValidateRange(clipOffset, ClipHeaderSize, source.Length, "Clip header");
        var blockHeader = source.Slice(clipOffset, ClipHeaderSize);
        cursor.Position = clipOffset;
        var streamed = ReadArray(cursor, source, 4);
        var streamedCount = cursor.ReadUInt64();
        // A binding table in the same object cannot describe more channels than its actual bytes.
        // Keep the 64-bit value without narrowing it to the stock layout's UInt32 field.
        if (streamedCount > long.MaxValue)
            throw new InvalidDataException("Relative streamed channel count cannot fit the object's binding table.");
        var frameCount = cursor.ReadInt32();
        var curveCount = cursor.ReadUInt32();
        var rate = cursor.ReadSingle();
        var begin = cursor.ReadSingle();
        if (frameCount < 0 || !float.IsFinite(begin) ||
            (frameCount > 0 && (!float.IsFinite(rate) || rate <= 0)))
            throw new InvalidDataException("Invalid relative dense frame count, time or sample rate.");
        var dense = ReadArray(cursor, source, 4);
        if (checked((long)frameCount * curveCount * 4) != dense.Length)
            throw new InvalidDataException("Relative dense samples do not match frameCount × curveCount.");
        var constant = ReadArray(cursor, source, 4);
        var tracks = ReadArray(cursor, source, 1);
        var aclCount = cursor.ReadUInt32();
        var database = ReadArray(cursor, source, 1, signed32Count: true);
        var scalarCount = cursor.ReadUInt64();
        if (cursor.Position != clipOffset + ClipHeaderSize)
            throw new InvalidDataException("Relative Clip header did not consume its declared physical fields.");

        var regions = new List<Region>
        {
            new(0, fixedHeaderEnd, "Muscle header"), new(clipOffset, ClipHeaderSize, "Clip header"),
            streamed, dense, constant, tracks, database, delta, reference,
        };
        var opaque = ValidateRegionsAndPreserveGaps(source, regions);
        var encoded = AclAnimationMetadataReader.Read(tracks.Source, aclCount, database.Source,
            scalarCount, parent.Order, cancellationToken);
        return new(streamed.Source, (long)streamedCount, frameCount, curveCount, rate, begin,
            dense.Source, constant.Source, new()
            {
                StartTime = start, StopTime = stop, OrientationOffsetY = orientation, Level = level,
                CycleOffset = cycle, Mirror = mirror, LoopTime = loop, LoopBlend = blend,
                LoopBlendOrientation = orientationBlend, LoopBlendPositionY = blendY, LoopBlendPositionXZ = blendXZ,
                KeepOriginalOrientation = keepOrientation, KeepOriginalPositionY = keepY,
                KeepOriginalPositionXZ = keepXZ, HeightFromFeet = height,
            }, parent.Order)
        {
            Acl = encoded,
            RelativeLayout = new(objectOffset, size, source, source.Slice(0, fixedHeaderEnd), human, transforms, indices,
                delta.Source, reference.Source, blockHeader, opaque),
        };
    }

    private static Region ReadArray(SourceCursor cursor, IRandomAccessSource source, int stride, bool signed32Count = false)
    {
        ulong count;
        if (signed32Count)
        {
            var signed = cursor.ReadInt32();
            if (signed < 0) throw new InvalidDataException($"Negative relative array count at 0x{cursor.Position - 4:X}.");
            count = (uint)signed;
        }
        else count = cursor.ReadUInt64();
        var offsetField = cursor.Position;
        var offset = ReadOffset(cursor);
        if (count > (ulong)(source.Length / stride))
            throw new InvalidDataException($"Relative array count {count} at 0x{offsetField:X} does not fit its muscle window (stride {stride}).");
        var length = (long)count * stride;
        ValidateRange(offset, length, source.Length, "Relative array");
        return new(offset, length, "Relative array", source.Slice(offset, length));
    }

    private static long ReadOffset(SourceCursor cursor)
    {
        var field = cursor.Position;
        var relative = cursor.ReadInt64();
        if (relative < -field || relative > cursor.Length - field)
            throw new InvalidDataException($"Relative offset {relative} at 0x{field:X} is outside its muscle window.");
        return field + relative;
    }

    private static void ValidateRange(long offset, long length, long available, string field)
    {
        if (offset < 0 || length < 0 || offset > available || length > available - offset)
            throw new InvalidDataException($"{field} at 0x{offset:X} ({length} bytes) exceeds its {available}-byte muscle window.");
    }

    private static ReadOnlyCollection<IRandomAccessSource> ValidateRegionsAndPreserveGaps(IRandomAccessSource source, List<Region> regions)
    {
        regions.RemoveAll(static region => region.Length == 0);
        regions.Sort(static (left, right) => left.Offset.CompareTo(right.Offset));
        var opaque = new List<IRandomAccessSource>();
        long consumed = 0;
        foreach (var region in regions)
        {
            if (region.Offset < consumed)
                throw new InvalidDataException($"{region.Name} at 0x{region.Offset:X} overlaps another relative muscle field.");
            if (region.Offset > consumed) opaque.Add(source.Slice(consumed, region.Offset - consumed));
            consumed = region.Offset + region.Length;
        }
        if (consumed < source.Length) opaque.Add(source.Slice(consumed, source.Length - consumed));
        return opaque.AsReadOnly();
    }

    private sealed record Region(long Offset, long Length, string Name, IRandomAccessSource? Slice = null)
    {
        public IRandomAccessSource Source => Slice ?? throw new InvalidOperationException("This header region has no array source.");
    }
}
