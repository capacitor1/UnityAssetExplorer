using System.Buffers.Binary;
using UnityAssetExplorer.Core.IO;
using UnityAssetExplorer.Core.IO.Buffers;

namespace UnityAssetExplorer.Core.Assets.Common;

/// <summary>Mesh/Sprite channel decoding over lazy inline or external vertex data.</summary>
internal static class VertexChannelReader
{
    public static float[] ReadFloats(VertexDataLayout layout, int channelIndex, UnityVersion version,
        bool bigEndian, int outputDimension = 0, CancellationToken cancellationToken = default)
    {
        var (channel, stream, format, size) = Validate(layout, channelIndex, version);
        var dimension = outputDimension == 0 ? channel.Dimension : outputDimension;
        if (dimension < 1 || dimension > channel.Dimension)
            throw new InvalidDataException($"Vertex channel {channelIndex} cannot provide {dimension} components.");
        var values = new float[ArrayCapacity.Length((long)layout.VertexCount * dimension)];
        ReadStrided(layout, channel, stream, dimension, (span, vertex, axis) =>
            values[vertex * dimension + axis] = VertexFormatInfo.ToFloat(span, format, bigEndian), cancellationToken);
        return values;
    }

    /// <summary>
    /// Reads one strided channel sequentially. The whole span the channel occupies is streamed once
    /// through an ordered window instead of seeking per vertex, which would invalidate the source
    /// cursor buffer and re-read a window per element.
    /// </summary>
    private static void ReadStrided(VertexDataLayout layout, ChannelInfo channel, StreamInfo stream,
        int dimension, StridedElementWriter writer, CancellationToken cancellationToken)
    {
        var size = VertexFormatInfo.GetSize(VertexDataReader.ToVertexFormat(channel.Format, layout.FormatEncoding));
        var start = stream.Offset + channel.Offset;
        var stride = stream.Stride;
        // A window covering many elements keeps reads sequential for interleaved layouts while
        // never observing more data than the channel occupies.
        var end = start + (layout.VertexCount == 0 ? 0 : (layout.VertexCount - 1L) * stride + (long)dimension * size);
        var total = Math.Max(0, end - start);
        var window = new byte[ArrayCapacity.Length(Math.Min(total, (long)WindowBytes))];
        var data = layout.Data;
        Span<byte> element = stackalloc byte[4];
        var filled = 0L;
        var filledStart = 0L;
        for (var vertex = 0; vertex < layout.VertexCount; vertex++)
        {
            if ((vertex & 1023) == 0) cancellationToken.ThrowIfCancellationRequested();
            var elementOffset = (long)vertex * stride;
            if (elementOffset < filledStart || elementOffset + dimension * size > filledStart + filled)
            {
                filledStart = elementOffset;
                filled = Math.Min(window.Length, total - filledStart);
                data.ReadExactly(start + filledStart, window.AsSpan(0, (int)filled));
            }
            var local = (int)(elementOffset - filledStart);
            for (var axis = 0; axis < dimension; axis++)
            {
                window.AsSpan(local + axis * size, size).CopyTo(element);
                writer(element[..size], vertex, axis);
            }
        }
    }

    private const int WindowBytes = 256 << 10;

    private delegate void StridedElementWriter(ReadOnlySpan<byte> bytes, int vertex, int axis);

    /// <summary>Decodes a normal packed into one float's bit pattern as 10:10:10 plus sign.</summary>
    public static float[] ReadPackedNormals101010(VertexDataLayout layout, int channelIndex, UnityVersion version,
        bool bigEndian, CancellationToken cancellationToken = default)
    {
        var values = ReadFloats(layout, channelIndex, version, bigEndian, 1, cancellationToken);
        var normals = new float[ArrayCapacity.Length((long)values.Length * 3)];
        for (var i = 0; i < values.Length; i++)
        {
            var raw = BitConverter.SingleToInt32Bits(values[i]);
            var r0y = (float)((raw << 22) >> 22);
            var r0z = (float)((raw << 12) >> 22);
            var r1y = 0.00195694715f * r0y;
            var r1z = 0.00195694715f * r0z;
            var r2x = 1f - Math.Abs(r1y);
            var r2y = 1f - Math.Abs(r1z);
            var r2z = 1f - Math.Abs(r1y);
            var r3z = r2x - Math.Abs(r1z);
            r2x = r3z < 0 ? 1f : 0f;
            r0y = r0y >= 0 ? 1f : 0f;
            r0z = r0z >= 0 ? 1f : 0f;
            r0y = r0y * 2f - 1f;
            r0z = r0z * 2f - 1f;
            r0y *= r2y;
            r0z *= r2z;
            var r3x = r2x == 1f ? r0y : r1y;
            var r3y = r2x == 1f ? r0z : r1z;
            var r0ySquared = r3x * r3x + r3y * r3y + r3z * r3z;
            // A zero packed normal would make 1/sqrt(0) infinite and turn every component into NaN.
            if (!(r0ySquared > 0f) || !float.IsFinite(r0ySquared))
                throw new InvalidDataException("Packed 10:10:10 normal has zero or non-finite magnitude.");
            var r0yInverse = 1f / MathF.Sqrt(r0ySquared);
            normals[i * 3] = r3x * r0yInverse;
            normals[i * 3 + 1] = r3y * r0yInverse;
            normals[i * 3 + 2] = r3z * r0yInverse;
        }

        return normals;
    }

    public static uint[] ReadUnsigned(VertexDataLayout layout, int channelIndex, UnityVersion version,
        bool bigEndian, CancellationToken cancellationToken = default)
    {
        var (channel, stream, format, size) = Validate(layout, channelIndex, version);
        var values = new uint[ArrayCapacity.Length((long)layout.VertexCount * channel.Dimension)];
        ReadStrided(layout, channel, stream, channel.Dimension, (bytes, vertex, axis) =>
        {
            // Never round a UInt32 bone index through Single (which loses integer precision).
            var value = format switch
            {
                VertexFormat.UInt8 => bytes[0],
                VertexFormat.UInt16 => bigEndian ? BinaryPrimitives.ReadUInt16BigEndian(bytes) : BinaryPrimitives.ReadUInt16LittleEndian(bytes),
                VertexFormat.UInt32 => bigEndian ? BinaryPrimitives.ReadUInt32BigEndian(bytes) : BinaryPrimitives.ReadUInt32LittleEndian(bytes),
                VertexFormat.SInt8 => PositiveInteger(unchecked((sbyte)bytes[0])),
                VertexFormat.SInt16 => PositiveInteger(bigEndian ? BinaryPrimitives.ReadInt16BigEndian(bytes) : BinaryPrimitives.ReadInt16LittleEndian(bytes)),
                VertexFormat.SInt32 => PositiveInteger(bigEndian ? BinaryPrimitives.ReadInt32BigEndian(bytes) : BinaryPrimitives.ReadInt32LittleEndian(bytes)),
                VertexFormat.Float or VertexFormat.Float16 => ExactUnsigned(VertexFormatInfo.ToFloat(bytes, format, bigEndian)),
                _ => throw new InvalidDataException("Bone-index channel cannot use a normalized vertex format."),
            };
            values[vertex * channel.Dimension + axis] = value;
        }, cancellationToken);
        return values;
    }

    private static uint ExactUnsigned(float value)
    {
        if (!float.IsFinite(value) || value < 0 || value != MathF.Truncate(value) || (double)value > uint.MaxValue)
            throw new InvalidDataException("Bone index is not an unsigned integer.");
        return (uint)value;
    }

    private static uint PositiveInteger(long value)
    {
        if (value < 0) throw new InvalidDataException("Bone index is negative.");
        return (uint)value;
    }

    private static (ChannelInfo Channel, StreamInfo Stream, VertexFormat Format, int Size) Validate(
        VertexDataLayout layout, int channelIndex, UnityVersion version)
    {
        if ((uint)channelIndex >= (uint)layout.Channels.Length)
            throw new InvalidDataException($"Vertex channel {channelIndex} does not exist.");
        var channel = layout.Channels[channelIndex];
        if (channel.Dimension is < 1 or > 4 || channel.Stream >= layout.Streams.Length)
            throw new InvalidDataException($"Vertex channel {channelIndex} has an invalid dimension/stream.");
        var stream = layout.Streams[channel.Stream];
        var format = VertexDataReader.ToVertexFormat(channel.Format, layout.FormatEncoding);
        var size = VertexFormatInfo.GetSize(format);
        var bytes = channel.Dimension * size;
        var end = checked(stream.Offset + channel.Offset +
            (layout.VertexCount == 0 ? 0 : stream.Stride * (layout.VertexCount - 1L)) + bytes);
        if (stream.Offset < 0 || stream.Stride < bytes || channel.Offset > stream.Stride - bytes ||
            (layout.VertexCount > 0 && end > layout.Data.Length))
            throw new InvalidDataException($"Vertex channel {channelIndex} exceeds its stride/data window.");
        return (channel, stream, format, size);
    }
}
