// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 UnityAssetExplorer contributors
// Envelope layout: Powzix/zao Ooz, kraken.cpp:501-600 and 4056-4185, shipped through AnimeStudio.
// This validates framing, not entropy/LZ instructions, and does not make Ooz fuzz safe.

using System.Buffers.Binary;

namespace UnityAssetExplorer.Native.Formats.Oodle;

internal static class OozFrameValidator
{
    internal static void Validate(ReadOnlySpan<byte> input, int decodedLength, string name,
        CancellationToken cancellationToken)
    {
        var position = 0;
        var offset = 0;
        var decoderType = 0;
        var stored = false;
        var checksums = false;
        while (offset < decodedLength)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if ((offset & 0x3FFFF) == 0)
            {
                Require(input, position, 2, name);
                var header = input[position++];
                if ((header & 0x3F) != 0x0C)
                    throw Invalid(name, position - 1, "invalid Ooz stream header");
                stored = (header & 0x40) != 0;
                var decoder = input[position++];
                decoderType = decoder & 0x7F;
                checksums = (decoder & 0x80) != 0;
                if (decoderType is not (5 or 6 or 10 or 11 or 12))
                    throw Invalid(name, position - 1, "decoder type is not supported by this Ooz binary");
            }

            var largeQuantum = decoderType is 6 or 10 or 12;
            var logicalBytes = Math.Min(largeQuantum ? 0x40000 : 0x4000, decodedLength - offset);
            var compressedBytes = logicalBytes;
            if (!stored)
            {
                if (largeQuantum)
                {
                    Require(input, position, 3, name);
                    var value = (input[position] << 16) | (input[position + 1] << 8) | input[position + 2];
                    position += 3;
                    var size = value & 0x3FFFF;
                    if (size == 0x3FFFF)
                    {
                        if ((value >> 18) != 1)
                            throw Invalid(name, position - 3, "invalid special Ooz quantum");
                        Require(input, position, 1, name);
                        position++;
                        compressedBytes = 0;
                    }
                    else
                    {
                        compressedBytes = size + 1;
                        if (checksums)
                        {
                            Require(input, position, 3, name);
                            position += 3;
                        }
                    }
                }
                else
                {
                    Require(input, position, 2, name);
                    var value = BinaryPrimitives.ReadUInt16BigEndian(input[position..]);
                    position += 2;
                    var size = value & 0x3FFF;
                    if (size == 0x3FFF)
                    {
                        switch (value >> 14)
                        {
                            case 0:
                                var distance = ReadWholeMatchDistance(input, ref position, name);
                                if (distance > (uint)offset)
                                    throw Invalid(name, position, "whole-match distance precedes the decoded block");
                                compressedBytes = 0;
                                break;
                            case 1:
                                Require(input, position, 1, name);
                                position++;
                                compressedBytes = 0;
                                break;
                            case 2:
                                compressedBytes = logicalBytes;
                                break;
                            default:
                                throw Invalid(name, position - 2, "invalid special Ooz quantum");
                        }
                    }
                    else
                    {
                        compressedBytes = size + 1;
                        if (checksums)
                        {
                            Require(input, position, 3, name);
                            position += 3;
                        }
                    }
                }
            }

            if (compressedBytes > logicalBytes)
                throw Invalid(name, position, "compressed quantum exceeds its declared logical quantum");
            Require(input, position, compressedBytes, name);
            position += compressedBytes;
            offset += logicalBytes;
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (position != input.Length)
            throw Invalid(name, position, "compressed bytes remain after the declared decoded length");
    }

    private static uint ReadWholeMatchDistance(ReadOnlySpan<byte> input, ref int position, string name)
    {
        Require(input, position, 2, name);
        var initial = BinaryPrimitives.ReadUInt16BigEndian(input[position..]);
        position += 2;
        if (initial >= 0x8000) return (uint)(initial - 0x8000 + 1);

        uint accumulated = 0;
        var shift = 0;
        while (true)
        {
            Require(input, position, 1, name);
            var part = input[position++];
            var value = (uint)(part < 0x80 ? part + 0x80 : part - 0x80);
            // The actual native representation is uint32, including its shifts, not an arbitrary varint budget.
            if (shift >= 32 || value > (uint.MaxValue >> shift) ||
                accumulated > uint.MaxValue - (value << shift))
                throw Invalid(name, position - 1, "whole-match encoding overflows native uint32 arithmetic");
            accumulated += value << shift;
            if ((part & 0x80) != 0) break;
            shift += 7;
        }

        var distance = 0x8000UL + initial + ((ulong)accumulated << 15) + 1;
        if (distance > uint.MaxValue)
            throw Invalid(name, position, "whole-match distance overflows native uint32 arithmetic");
        return (uint)distance;
    }

    private static void Require(ReadOnlySpan<byte> input, int position, int length, string name)
    {
        if (length < 0 || position < 0 || position > input.Length || length > input.Length - position)
            throw Invalid(name, position, "truncated Ooz header or quantum");
    }

    private static InvalidDataException Invalid(string name, int offset, string reason) =>
        new($"Ooz block '{name}' at compressed offset {offset}: {reason}.");
}
