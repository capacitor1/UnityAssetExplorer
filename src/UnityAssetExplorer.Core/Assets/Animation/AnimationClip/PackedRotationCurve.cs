// Packed quaternion layout: AnimeStudio/AssetStudio (MIT). See THIRD-PARTY-NOTICES.md.
using System.Numerics;
using UnityAssetExplorer.Core.Assets.Common;
using UnityAssetExplorer.Core.Assets.Mesh;
using UnityAssetExplorer.Core.IO.Buffers;

namespace UnityAssetExplorer.Core.Assets.Animation.AnimationClip;

public sealed record PackedRotationCurve(
    string Path, PackedIntVector Times, uint ValueCount, byte[] Values, PackedFloatVector Slopes,
    int PreInfinity, int PostInfinity)
{
    internal static PackedRotationCurve Read(SourceCursor cursor)
    {
        var path = cursor.ReadAlignedString();
        var times = PackedIntVector.Read(ref cursor);
        var count = cursor.ReadUInt32();
        var bytes = cursor.ReadCount(1);
        if ((long)count * 32 > (long)bytes * 8)
            throw new InvalidDataException("Compressed quaternion data cannot contain its declared keys.");
        var values = cursor.ReadBytes(bytes);
        cursor.Align(4);
        var slopes = PackedFloatVector.Read(ref cursor);
        return new(path, times, count, values, slopes, cursor.ReadInt32(), cursor.ReadInt32());
    }

    internal AnimationCurveData Decode(CancellationToken cancellationToken)
    {
        if (ValueCount != Times.NumItems)
            throw new InvalidDataException("Compressed quaternion times/value counts differ.");
        var times = Times.UnpackInts(cancellationToken);
        var keys = new AnimationCurveKey[ArrayCapacity.Length(ValueCount)];
        var reader = new PackedBitReader(Values);
        long time = 0;
        for (var i = 0; i < keys.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var flags = reader.Read(3);
            var missing = (int)(flags & 3);
            var q = Vector4.Zero;
            var sum = 0d;
            for (var axis = 0; axis < 4; axis++)
            {
                if (axis == missing) continue;
                var width = (missing + 1) % 4 == axis ? 9 : 10;
                var value = reader.Read(width) / (0.5f * ((1 << width) - 1)) - 1;
                q[axis] = value;
                sum += (double)value * value;
            }
            // A decoded quaternion must be representable: three components whose squares already
            // exceed one mean the packed data is corrupt, not a value to silently clamp.
            if (sum > 1d + 1e-6)
                throw new InvalidDataException("Compressed rotation components exceed a unit quaternion.");
            q[missing] = (float)Math.Sqrt(1 - sum) * ((flags & 4) == 0 ? 1 : -1);
            if (times[i] < 0) throw new InvalidDataException("Compressed rotation has a negative time delta.");
            time = checked(time + times[i]);
            var seconds = (float)(time * 0.01);
            if (i > 0 && seconds <= keys[i - 1].Time)
                throw new InvalidDataException("Compressed rotation times are not strictly increasing.");
            keys[i] = new(seconds, q, default, default);
        }
        return new() { Kind = AnimationCurveKind.Rotation, Path = Path, Attribute = 2,
            Keys = keys, PreInfinity = PreInfinity, PostInfinity = PostInfinity, LinearSamples = true };
    }
}
