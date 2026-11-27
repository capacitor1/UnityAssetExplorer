using System.Buffers.Binary;
using UnityAssetExplorer.Core.Diagnostics;
using UnityAssetExplorer.Core.IO.Buffers;
using UnityAssetExplorer.Core.IO;

namespace UnityAssetExplorer.Core.Assets.Common;

/// <summary>Independent vertex-block facts; format encoding and attribute order are not file versions.</summary>
public static class VertexLayoutHints
{
    public const string HasCurrentChannels = "vertex.hasCurrentChannels";
    public const string FormatEncoding = "vertex.formatEncoding";
    public const string AttributeOrder = "vertex.attributeOrder";
}

internal enum VertexFormatEncoding { Legacy, Unity2017, Unity2019 }
internal enum VertexAttributeOrder { ColorBeforeUv, TangentBeforeColor }

/// <summary>One shader channel inside a vertex stream.</summary>
internal readonly record struct ChannelInfo(byte Stream, byte Offset, byte Format, byte Dimension);

/// <summary>One vertex stream: which channels it holds, its offset in the data block and its stride.</summary>
internal readonly record struct StreamInfo(uint ChannelMask, long Offset, long Stride);

/// <summary>
/// A parsed <c>VertexData</c> block. <see cref="Data"/> is replaced when Unity 2018.3+ moves the
/// vertex stream into an external <c>.resS</c> resource.
/// </summary>
internal sealed class VertexDataLayout
{
    public VertexDataLayout(int vertexCount, ChannelInfo[] channels, StreamInfo[] streams, IRandomAccessSource data,
        VertexFormatEncoding formatEncoding = VertexFormatEncoding.Unity2019,
        VertexAttributeOrder attributeOrder = VertexAttributeOrder.TangentBeforeColor, uint? currentChannels = null)
    {
        VertexCount = vertexCount;
        Channels = channels;
        Streams = streams;
        Data = data;
        FormatEncoding = formatEncoding;
        AttributeOrder = attributeOrder;
        CurrentChannels = currentChannels;
    }

    public int VertexCount { get; }

    public ChannelInfo[] Channels { get; }

    public StreamInfo[] Streams { get; }

    public IRandomAccessSource Data { get; set; }
    public VertexFormatEncoding FormatEncoding { get; }
    public VertexAttributeOrder AttributeOrder { get; }
    public uint? CurrentChannels { get; }
}

/// <summary>Vertex component format, following the 2019+ Unity enum.</summary>
internal enum VertexFormat
{
    Float = 0,
    Float16 = 1,
    UNorm8 = 2,
    SNorm8 = 3,
    UNorm16 = 4,
    SNorm16 = 5,
    UInt8 = 6,
    SInt8 = 7,
    UInt16 = 8,
    SInt16 = 9,
    UInt32 = 10,
    SInt32 = 11,
}

internal static class VertexFormatInfo
{
    public static int GetSize(VertexFormat format) => format switch
    {
        VertexFormat.Float or VertexFormat.UInt32 or VertexFormat.SInt32 => 4,
        VertexFormat.Float16 or VertexFormat.UNorm16 or VertexFormat.SNorm16 or
            VertexFormat.UInt16 or VertexFormat.SInt16 => 2,
        _ => 1,
    };

    public static float ToFloat(ReadOnlySpan<byte> data, VertexFormat format, bool swapBytes)
    {
        return format switch
        {
            VertexFormat.Float => swapBytes
                ? BitConverter.Int32BitsToSingle((int)ReadUInt32(data, swap: true))
                : BinaryPrimitives.ReadSingleLittleEndian(data),
            VertexFormat.Float16 => (float)BitConverter.UInt16BitsToHalf(ReadUInt16(data, swapBytes)),
            VertexFormat.UNorm8 => data[0] / 255f,
            VertexFormat.SNorm8 => MathF.Max((sbyte)data[0] / 127f, -1f),
            VertexFormat.UNorm16 => ReadUInt16(data, swapBytes) / 65535f,
            VertexFormat.SNorm16 => MathF.Max((short)ReadUInt16(data, swapBytes) / 32767f, -1f),
            VertexFormat.UInt8 => data[0],
            VertexFormat.SInt8 => (sbyte)data[0],
            VertexFormat.UInt16 => ReadUInt16(data, swapBytes),
            VertexFormat.SInt16 => (short)ReadUInt16(data, swapBytes),
            VertexFormat.UInt32 => ReadUInt32(data, swapBytes),
            VertexFormat.SInt32 => (int)ReadUInt32(data, swapBytes),
            _ => 0,
        };
    }

    private static ushort ReadUInt16(ReadOnlySpan<byte> data, bool swap)
        => swap
            ? (ushort)((data[0] << 8) | data[1])
            : BinaryPrimitives.ReadUInt16LittleEndian(data);

    private static uint ReadUInt32(ReadOnlySpan<byte> data, bool swap)
        => swap
            ? ((uint)data[0] << 24) | ((uint)data[1] << 16) | ((uint)data[2] << 8) | data[3]
            : BinaryPrimitives.ReadUInt32LittleEndian(data);
}

/// <summary>
/// Reads the <c>VertexData</c> block shared by <c>Mesh</c> and <c>Sprite</c>. Field order follows
/// AnimeStudio's <c>VertexData</c> reader; only the layout is parsed, channel values are decoded by
/// the caller.
/// </summary>
internal static class VertexDataReader
{
    public static VertexDataLayout Read(
        ref SourceCursor cursor,
        UnityVersion version,
        string ownerName,
        AssetHints? hints = null)
    {
        uint? currentChannels = null;
        if (hints?.FindBool(VertexLayoutHints.HasCurrentChannels) ?? version.Major < 2018)
        {
            currentChannels = cursor.ReadUInt32();
        }
        var defaultOrder = version.AtLeast(2018, 2)
            ? VertexAttributeOrder.TangentBeforeColor : VertexAttributeOrder.ColorBeforeUv;
        var encoding = (VertexFormatEncoding)(hints?.FindInt(VertexLayoutHints.FormatEncoding) ?? (int)EncodingFor(version));
        var attributeOrder = (VertexAttributeOrder)(hints?.FindInt(VertexLayoutHints.AttributeOrder) ?? (int)defaultOrder);
        if (!Enum.IsDefined(encoding) || !Enum.IsDefined(attributeOrder))
            throw new InvalidDataException($"{ownerName} has an unknown declared vertex encoding/attribute order.");

        var vertexCount = cursor.ReadInt32();
        if (vertexCount < 0)
        {
            throw new InvalidDataException($"{ownerName} vertex count {vertexCount} is invalid.");
        }

        var channels = Array.Empty<ChannelInfo>();
        if (version.Major >= 4)
        {
            var channelCount = cursor.ReadCount(4, trailingBytes: 4);
            channels = new ChannelInfo[ArrayCapacity.Length(channelCount)];
            for (var i = 0; i < channelCount; i++)
            {
                channels[i] = new ChannelInfo(
                    cursor.ReadByte(),
                    cursor.ReadByte(),
                    cursor.ReadByte(),
                    (byte)(cursor.ReadByte() & 0xF));
            }
        }

        StreamInfo[] streams;
        if (version.Major < 5)
        {
            var streamCount = version.Major < 4 ? 4 : cursor.ReadInt32();
            if (streamCount < 0)
            {
                throw new InvalidDataException($"{ownerName} stream count {streamCount} is invalid.");
            }

            cursor.ValidateCount(streamCount, version.Major < 4 ? 16 : 12, trailingBytes: 4);
            streams = new StreamInfo[ArrayCapacity.Length(streamCount)];
            for (var i = 0; i < streamCount; i++)
            {
                var channelMask = cursor.ReadUInt32();
                var offset = cursor.ReadUInt32();
                long stride;
                if (version.Major < 4)
                {
                    stride = cursor.ReadUInt32();
                    cursor.Skip(4); // align
                }
                else
                {
                    stride = cursor.ReadByte();
                    cursor.Skip(1); // dividerOp
                    cursor.Skip(2); // frequency
                }

                streams[i] = new StreamInfo(channelMask, offset, stride);
            }

            if (version.Major < 4)
            {
                channels = BuildChannelsFromStreams(streams);
            }
        }
        else
        {
            streams = BuildStreams(channels, vertexCount, version, encoding);
        }

        var dataSize = cursor.ReadCount(1);
        var data = cursor.ReadSlice(dataSize);
        cursor.Align(4);

        return new VertexDataLayout(vertexCount, channels, streams, data, encoding, attributeOrder, currentChannels);
    }

    public static StreamInfo[] BuildStreams(ChannelInfo[] channels, int vertexCount, UnityVersion version,
        VertexFormatEncoding? formatEncoding = null)
    {
        var streamCount = channels.Length == 0 ? 0 : channels.Max(channel => (int)channel.Stream) + 1;
        var streams = new StreamInfo[streamCount];
        var offset = 0L;

        for (var s = 0; s < streamCount; s++)
        {
            uint mask = 0;
            var stride = 0;
            for (var chn = 0; chn < channels.Length; chn++)
            {
                var channel = channels[chn];
                if (channel.Stream == s && channel.Dimension > 0)
                {
                    // The serialized mask has exactly 32 bits; a 33rd+ channel cannot be expressed
                    // and would be silently lost by a wrap-around shift.
                    if (chn >= 32)
                        throw new InvalidDataException("Vertex data has more channels than the 32-bit stream mask can represent.");
                    mask |= 1u << chn;
                    if (channel.Dimension > 4) throw new InvalidDataException("Vertex channel dimension is not in Unity's 1..4 range.");
                    stride = Math.Max(stride, channel.Offset + channel.Dimension * VertexFormatInfo.GetSize(
                        ToVertexFormat(channel.Format, formatEncoding ?? EncodingFor(version))));
                }
            }

            streams[s] = new StreamInfo(mask, offset, stride);
            offset = checked(offset + (long)vertexCount * stride);
            offset = checked(offset + 15) & ~15L;
        }

        return streams;
    }

    public static VertexFormat ToVertexFormat(byte format, UnityVersion version)
        => ToVertexFormat(format, EncodingFor(version));

    public static VertexFormatEncoding EncodingFor(UnityVersion version)
        => version.Major >= 2019 ? VertexFormatEncoding.Unity2019 : version.Major >= 2017
            ? VertexFormatEncoding.Unity2017 : VertexFormatEncoding.Legacy;

    public static VertexFormat ToVertexFormat(byte format, VertexFormatEncoding encoding)
    {
        if (encoding == VertexFormatEncoding.Unity2019)
        {
            return format <= (byte)VertexFormat.SInt32
                ? (VertexFormat)format
                : throw new InvalidDataException($"Unknown vertex format {format}.");
        }

        if (encoding == VertexFormatEncoding.Unity2017)
        {
            // VertexFormat2017: Color is 2, UNorm8 3, SNorm8 4, ... SInt32 12.
            return format switch
            {
                0 => VertexFormat.Float,
                1 => VertexFormat.Float16,
                2 => VertexFormat.UNorm8,
                3 => VertexFormat.UNorm8,
                4 => VertexFormat.SNorm8,
                5 => VertexFormat.UNorm16,
                6 => VertexFormat.SNorm16,
                7 => VertexFormat.UInt8,
                8 => VertexFormat.SInt8,
                9 => VertexFormat.UInt16,
                10 => VertexFormat.SInt16,
                11 => VertexFormat.UInt32,
                12 => VertexFormat.SInt32,
                _ => throw new InvalidDataException($"Unknown vertex format {format}."),
            };
        }

        if (encoding != VertexFormatEncoding.Legacy)
            throw new InvalidDataException($"Unknown vertex format encoding {encoding}.");
        // VertexChannelFormat: Float, Float16, Color, Byte, UInt32.
        return format switch
        {
            0 => VertexFormat.Float,
            1 => VertexFormat.Float16,
            2 => VertexFormat.UNorm8,
            3 => VertexFormat.UInt8,
            4 => VertexFormat.UInt32,
            _ => throw new InvalidDataException($"Unknown vertex format {format}."),
        };
    }

    private static ChannelInfo[] BuildChannelsFromStreams(StreamInfo[] streams)
    {
        var channels = new ChannelInfo[6];
        for (var s = 0; s < streams.Length; s++)
        {
            var stream = streams[s];
            byte offset = 0;
            for (var i = 0; i < 6; i++)
            {
                if ((stream.ChannelMask & (1u << i)) == 0)
                {
                    continue;
                }

                var (format, dimension) = i switch
                {
                    0 or 1 => (0, 3), // position / normal: float3
                    2 => (2, 4),      // colour: Color (UNorm8 x4)
                    3 or 4 => (0, 2), // UV0 / UV1: float2
                    _ => (0, 4),      // tangent: float4
                };

                channels[i] = new ChannelInfo((byte)s, offset, (byte)format, (byte)dimension);
                offset += (byte)(dimension * VertexFormatInfo.GetSize(ToVertexFormat((byte)format, UnityVersion.Legacy4)));
            }
        }

        return channels;
    }
}
