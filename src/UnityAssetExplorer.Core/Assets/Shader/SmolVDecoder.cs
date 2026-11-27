// SMOL-V algorithm/opcode metadata: aras-p/smol-v (MIT), via AnimeStudio/AssetStudio (MIT).
// Rewritten with bounded spans, strict varints and exact instruction/output length checks.
using System.Buffers.Binary;
using UnityAssetExplorer.Core.IO.Buffers;

namespace UnityAssetExplorer.Core.Assets.Shader;

internal static class SmolVDecoder
{
    internal const uint Magic = 0x534D4F4C;
    internal const uint SpirVMagic = 0x07230203;

    internal static byte[] Decode(ReadOnlySpan<byte> input, CancellationToken cancellationToken)
    {
        if (input.Length < 24 || BinaryPrimitives.ReadUInt32LittleEndian(input) != Magic)
            throw new InvalidDataException("Invalid SMOL-V header.");
        var versionField = BinaryPrimitives.ReadUInt32LittleEndian(input[4..]);
        var encodingVersion = versionField >> 24;
        var spirvVersion = versionField & 0x00FFFFFF;
        if (encodingVersion > 1 || spirvVersion is < 0x10000 or > 0x10600)
            throw new NotSupportedException($"Unsupported SMOL-V version 0x{versionField:X}.");
        var length = BinaryPrimitives.ReadInt32LittleEndian(input[20..]);
        if (length < 20 || (length & 3) != 0)
            throw new InvalidDataException("SMOL-V decoded length is invalid.");
        // Encoding version 0 has two historical layouts that share the same header: the 2016 layout
        // (raw Decorate deltas, no MemberDecorate runs) and the 2020 layout (zigzag deltas and
        // MemberDecorate runs). Version 1 is always the 2020 layout with the extended opcode table.
        // Decode the current layout first and fall back only when that exact-length decode fails.
        if (encodingVersion == 0)
        {
            try
            {
                return DecodeBody(input, length, spirvVersion, OpDataV0, legacy: false, cancellationToken);
            }
            catch (InvalidDataException)
            {
                return DecodeBody(input, length, spirvVersion, OpDataV0, legacy: true, cancellationToken);
            }
        }
        return DecodeBody(input, length, spirvVersion, OpDataV1, legacy: false, cancellationToken);
    }

    private static byte[] DecodeBody(ReadOnlySpan<byte> input, int length, uint spirvVersion,
        ReadOnlySpan<byte> table, bool legacy, CancellationToken cancellationToken)
    {
        var output = new byte[ArrayCapacity.Length(length)];
        BinaryPrimitives.WriteUInt32LittleEndian(output, SpirVMagic);
        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(4), spirvVersion);
        input.Slice(8, 12).CopyTo(output.AsSpan(8));
        input = input[24..];
        var position = 20;
        var previousResult = 0;
        var previousDecorate = 0;
        while (!input.IsEmpty)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var encoded = Varint(ref input);
            var count = (((encoded >> 20) << 4) | ((encoded >> 4) & 15)) + 1;
            var op = Remap(((encoded >> 4) & 0xFFF0) | (encoded & 15));
            count += op switch { 79 or 13 => 4u, 71 => 2u, 61 or 65 => 3u, _ => 0u };
            if (count > ushort.MaxValue || count > (output.Length - position) / 4)
                throw new InvalidDataException("SMOL-V instruction exceeds declared output length.");
            var end = position + (int)count * 4;
            var compactShuffle = op == 13;
            if (compactShuffle) op = 79;
            Put(output, ref position, end, (count << 16) | op);
            var metadata = op < table.Length ? table[(int)op] : (byte)0;
            if ((metadata & 2) != 0) Put(output, ref position, end, Varint(ref input));
            if ((metadata & 1) != 0)
            {
                previousResult = unchecked(previousResult + Zigzag(Varint(ref input)));
                Put(output, ref position, end, unchecked((uint)previousResult));
            }
            if (op is 71 or 72)
            {
                var raw = Varint(ref input);
                if (!legacy) raw = unchecked((uint)Zigzag(raw));
                previousDecorate = unchecked(previousDecorate + (int)raw);
                Put(output, ref position, end, unchecked((uint)previousDecorate));
                if (!legacy && op == 72)
                {
                    DecodeMemberDecorationRun(ref input, output, ref position, unchecked((uint)previousDecorate));
                    continue;
                }
            }
            var relativeCount = unchecked((sbyte)metadata) >> 3;
            if (legacy)
            {
                var inverted = relativeCount < 0;
                relativeCount = Math.Abs(relativeCount);
                for (var i = 0; i < relativeCount && position < end; i++)
                {
                    var delta = Varint(ref input);
                    var value = inverted ? Zigzag(delta) : unchecked((int)delta);
                    Put(output, ref position, end, unchecked((uint)(previousResult - value)));
                }
            }
            else
            {
                relativeCount = Math.Abs(relativeCount);
                for (var i = 0; i < relativeCount && position < end; i++)
                {
                    var value = Zigzag(Varint(ref input));
                    Put(output, ref position, end, unchecked((uint)(previousResult - value)));
                }
            }
            if (compactShuffle && count <= 9)
            {
                if (input.IsEmpty) throw new InvalidDataException("Truncated SMOL-V swizzle.");
                var swizzle = input[0];
                input = input[1..];
                for (var i = 0; position < end; i++)
                    Put(output, ref position, end, (uint)(swizzle >> (6 - i * 2)) & 3);
            }
            else
            {
                while (position < end)
                {
                    uint word;
                    if ((metadata & 4) != 0) word = Varint(ref input);
                    else
                    {
                        if (input.Length < 4) throw new InvalidDataException("Truncated SMOL-V literal word.");
                        word = BinaryPrimitives.ReadUInt32LittleEndian(input);
                        input = input[4..];
                    }
                    Put(output, ref position, end, word);
                }
            }
            if (position != end) throw new InvalidDataException("SMOL-V instruction length mismatch.");
        }
        if (position != output.Length) throw new InvalidDataException("SMOL-V output length mismatch.");
        return output;
    }

    /// <summary>
    /// The 2020 encoding stores a run of MemberDecorate instructions that share one type as a single
    /// token: a record count followed by member-index deltas, decoration ids, optional decoration
    /// lengths and Offset value deltas. The first record's opcode and target were already written.
    /// </summary>
    private static void DecodeMemberDecorationRun(ref ReadOnlySpan<byte> input, Span<byte> output,
        ref int position, uint previousDecorate)
    {
        if (input.IsEmpty) throw new InvalidDataException("Truncated SMOL-V MemberDecorate run.");
        var recordCount = input[0];
        input = input[1..];
        var previousIndex = 0;
        var previousOffset = 0;
        for (var record = 0; record < recordCount; record++)
        {
            var memberIndex = unchecked((int)(Varint(ref input) + (uint)previousIndex));
            previousIndex = memberIndex;
            var decoration = Varint(ref input);
            var extra = DecorationExtraOps(decoration);
            ulong memberLength = extra < 0 ? (ulong)Varint(ref input) + 4 : (ulong)(4 + extra);
            if (memberLength > ushort.MaxValue)
                throw new InvalidDataException("SMOL-V MemberDecorate length exceeds the 16-bit instruction field.");
            if (record != 0)
            {
                Put(output, ref position, output.Length, ((uint)memberLength << 16) | 72);
                Put(output, ref position, output.Length, previousDecorate);
            }
            Put(output, ref position, output.Length, unchecked((uint)memberIndex));
            Put(output, ref position, output.Length, decoration);
            if (decoration == 35)
            {
                if (memberLength != 5)
                    throw new InvalidDataException("SMOL-V Offset decoration has an invalid length.");
                var value = unchecked(Varint(ref input) + (uint)previousOffset);
                Put(output, ref position, output.Length, value);
                previousOffset = unchecked((int)value);
            }
            else
            {
                for (uint field = 4; field < memberLength; field++)
                    Put(output, ref position, output.Length, Varint(ref input));
            }
        }
    }

    private static int DecorationExtraOps(uint decoration) => decoration switch
    {
        0 or (>= 2 and <= 5) => 0,
        >= 29 and <= 37 => 1,
        _ => -1,
    };

    private static void Put(Span<byte> output, ref int position, int end, uint value)
    {
        if (position > end - 4) throw new InvalidDataException("SMOL-V operands exceed instruction length.");
        BinaryPrimitives.WriteUInt32LittleEndian(output[position..], value);
        position += 4;
    }

    private static uint Varint(ref ReadOnlySpan<byte> input)
    {
        uint value = 0;
        for (var shift = 0; shift <= 28; shift += 7)
        {
            if (input.IsEmpty) throw new InvalidDataException("Truncated SMOL-V varint.");
            var b = input[0];
            input = input[1..];
            if (shift == 28 && b > 15) throw new InvalidDataException("SMOL-V varint overflow.");
            value |= (uint)(b & 127) << shift;
            if ((b & 128) == 0) return value;
        }
        throw new InvalidDataException("Invalid SMOL-V varint.");
    }

    private static int Zigzag(uint value) => unchecked((int)(value >> 1) ^ -((int)value & 1));
    private static uint Remap(uint op) => op switch
    {
        71 => 0, 0 => 71, 61 => 1, 1 => 61, 62 => 2, 2 => 62, 65 => 3, 3 => 65,
        79 => 4, 4 => 79, 72 => 7, 7 => 72, 248 => 8, 8 => 248, 59 => 9, 9 => 59,
        133 => 10, 10 => 133, 129 => 11, 11 => 129, 32 => 14, 14 => 32, 127 => 15, 15 => 127,
        _ => op,
    };

    // bit0: result, bit1: type, bit2: varint rest, bits3..7: signed delta operand count.
    // Packed from AnimeStudio.Utility/Smolv/OpData.cs (the 2016 encoding), in opcode order.
    private static ReadOnlySpan<byte> OpDataV0 =>
    [
        0, 3, 0, 4, 0, 0, 0, 0, 4, 3, 0, 1, 7, 23, 4, 4, 4, 4, 3, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5,
        5, 5, 5, 5, 5, 5, 5, 4, 3, 3, 3, 3, 75, 7, 3, 3, 3, 3, 3, 75, 3, 3, 7, 3, 0, 75, 3, 7, 3, 15, 20, 0,
        0, 7, 3, 3, 3, 3, 3, 4, 4, 1, 0, 0, 3, 15, 23, 23, 75, 15, 23, 11, 3, 3, 3, 23, 23, 31, 31, 23, 23, 31, 31, 23,
        31, 31, 23, 28, 11, 11, 11, 19, 11, 19, 11, 11, 3, 11, 11, 11, 11, 11, 11, 11, 11, 11, 11, 11, 11, 11, 11, 15, 11, 3, 11, 11,
        19, 19, 19, 19, 19, 19, 19, 19, 19, 19, 19, 19, 19, 19, 19, 19, 19, 19, 19, 19, 19, 19, 19, 19, 19, 3, 11, 11, 11, 11, 11, 11,
        11, 19, 19, 19, 19, 19, 19, 19, 11, 27, 19, 19, 19, 19, 19, 19, 19, 19, 19, 19, 19, 19, 19, 19, 19, 19, 19, 19, 19, 19, 19, 19,
        3, 3, 19, 19, 19, 19, 19, 19, 11, 35, 27, 27, 11, 11, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 0, 0, 0, 0, 3, 3,
        232, 240, 3, 3, 0, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 244, 252, 1, 248, 236, 0, 0, 0, 0, 0,
        0, 0, 3, 3, 0, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 0, 0, 3, 3, 3, 3, 3, 0,
        0, 3, 3, 3, 3, 3, 3, 3, 3, 0, 0, 3, 3, 0, 0, 3, 3, 23, 23, 31, 31, 23, 23, 31, 31, 23, 31, 31, 11, 0, 3, 0,
        3, 3, 3, 3, 3, 3, 3, 3, 7, 244, 3,
    ];

    // Extended table used by encoding version 1 (2020 February): entries 0..330 match the 2016
    // table with non-negative delta magnitudes; 331..366 add ExecutionModeId..GroupNonUniformQuadSwap.
    private static ReadOnlySpan<byte> OpDataV1 =>
    [
        0, 3, 0, 4, 0, 0, 0, 0, 4, 3, 0, 1, 7, 23, 4, 4,
        4, 4, 3, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5,
        5, 5, 5, 5, 5, 5, 5, 4, 3, 3, 3, 3, 75, 7, 3, 3,
        3, 3, 3, 75, 3, 3, 7, 3, 0, 75, 3, 7, 3, 15, 20, 0,
        0, 7, 3, 3, 3, 3, 3, 4, 4, 1, 0, 0, 3, 15, 23, 23,
        75, 15, 23, 11, 3, 3, 3, 23, 23, 31, 31, 23, 23, 31, 31, 23,
        31, 31, 23, 28, 11, 11, 11, 19, 11, 19, 11, 11, 3, 11, 11, 11,
        11, 11, 11, 11, 11, 11, 11, 11, 11, 11, 11, 15, 11, 3, 11, 11,
        19, 19, 19, 19, 19, 19, 19, 19, 19, 19, 19, 19, 19, 19, 19, 19,
        19, 19, 19, 19, 19, 19, 19, 19, 19, 3, 11, 11, 11, 11, 11, 11,
        11, 19, 19, 19, 19, 19, 19, 19, 11, 27, 19, 19, 19, 19, 19, 19,
        19, 19, 19, 19, 19, 19, 19, 19, 19, 19, 19, 19, 19, 19, 19, 19,
        3, 3, 19, 19, 19, 19, 19, 19, 11, 35, 27, 27, 11, 11, 3, 3,
        3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 0, 0, 0, 0, 3, 3,
        24, 16, 3, 3, 0, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3,
        3, 3, 3, 3, 3, 3, 20, 12, 1, 8, 28, 0, 0, 0, 0, 0,
        0, 0, 3, 3, 0, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3,
        3, 3, 3, 3, 3, 3, 3, 3, 0, 0, 3, 3, 3, 3, 3, 0,
        0, 3, 3, 3, 3, 3, 3, 3, 3, 0, 0, 3, 3, 0, 0, 3,
        3, 23, 23, 31, 31, 23, 23, 31, 31, 23, 31, 31, 11, 0, 3, 0,
        3, 3, 3, 3, 3, 3, 3, 3, 7, 20, 3, 4, 4, 15, 15, 15,
        15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15,
        15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15,
    ];
}
