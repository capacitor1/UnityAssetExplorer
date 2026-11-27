using System.Buffers;
using System.Buffers.Binary;

namespace UnityAssetExplorer.Core.Assets.GameObject;

internal enum GltfFloatConversion { None, MirrorX, Normal, Uv, Matrix }

/// <summary>One fixed-size buffer, no second vertex/index/matrix array.</summary>
internal static class GltfArrayWriter
{
    public static void Floats(Stream output, float[] values, int sourceDimension, int dimension, int count,
        GltfFloatConversion conversion, CancellationToken ct)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(1 << 16);
        var used = 0;
        try
        {
            for (var i = 0; i < count; i++)
            {
                if ((i & 1023) == 0) ct.ThrowIfCancellationRequested();
                double length = 1;
                if (conversion == GltfFloatConversion.Normal)
                {
                    var offset = i * sourceDimension;
                    var x = values[offset]; var y = values[offset + 1]; var z = values[offset + 2];
                    length = Math.Sqrt((double)x * x + (double)y * y + (double)z * z);
                    if (!(length > 0) || !double.IsFinite(length))
                        throw new InvalidDataException("Mesh has an invalid zero/nonfinite normal.");
                }
                for (var axis = 0; axis < dimension; axis++)
                {
                    // ArrayPool may return a buffer longer than the request; never assume multiples
                    // of the element size line up with its length.
                    if (used + 4 > buffer.Length) { output.Write(buffer.AsSpan(0, used)); used = 0; }
                    var value = axis < sourceDimension ? values[i * sourceDimension + axis] : 0;
                    if (!float.IsFinite(value)) throw new InvalidDataException("Mesh contains a nonfinite vertex attribute.");
                    if (conversion is GltfFloatConversion.MirrorX or GltfFloatConversion.Normal && axis == 0) value = -value;
                    if (conversion == GltfFloatConversion.Normal) value = (float)(value / length);
                    if (conversion == GltfFloatConversion.Uv && axis == 1) value = 1 - value;
                    if (conversion == GltfFloatConversion.Matrix && ((axis / 4 == 0) != (axis % 4 == 0))) value = -value;
                    BinaryPrimitives.WriteSingleLittleEndian(buffer.AsSpan(used, 4), value == 0 ? 0 : value);
                    used += 4;
                }
            }
            if (used > 0) output.Write(buffer.AsSpan(0, used));
        }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
    }

    public static void UInts(Stream output, IEnumerable<uint> values, bool shortValues, CancellationToken ct)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(1 << 16);
        var used = 0;
        try
        {
            foreach (var value in values)
            {
                var width = shortValues ? 2 : 4;
                if (used + width > buffer.Length) { ct.ThrowIfCancellationRequested(); output.Write(buffer.AsSpan(0, used)); used = 0; }
                if (shortValues)
                {
                    if (value > ushort.MaxValue) throw new InvalidDataException("Joint index is not representable by glTF UNSIGNED_SHORT.");
                    BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(used, 2), (ushort)value); used += 2;
                }
                else { BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(used, 4), value); used += 4; }
            }
            if (used > 0) output.Write(buffer.AsSpan(0, used));
        }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
    }
}
