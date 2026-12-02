// Petit Planet bundle cipher: AnimeStudio/Crypto/HygUtils.cs and BlbUtils.cs (MIT).
// Rewritten with immutable tables and fixed spans; the AES-shaped transform is bespoke
// (custom S-box, XOR-substitute, round-key XOR), not standard AES.
using System.Buffers.Binary;

namespace UnityAssetExplorer.Core.Games.PetitPlanet.Crypto;

internal static class PetitPlanetCipher
{
    /// <summary>
    /// Decrypts one 16-byte-or-longer prefix in place. The bundle header stores its two keys in
    /// scrambled form; the blocks-info and data-block lengths are used verbatim as keys.
    /// </summary>
    internal static void Decrypt(Span<byte> buffer, ulong key1, ulong key2, bool keysAreScrambled)
    {
        if (buffer.Length < 16)
        {
            throw new InvalidDataException(
                $"Petit Planet cipher input is {buffer.Length} bytes; its fixed prefix is 16 bytes.");
        }

        if (keysAreScrambled)
        {
            // Byte/word lane swaps copied from the game's own key schedule. All shifts are on
            // 64-bit unsigned values; the two 32-bit halves of key2 are permuted independently.
            var descrambledKey1 = (((key1 << 16) | (key1 & 0xFF00)) << 8) |
                ((((key1 >> 16) & 0xFFFF) | (key1 & 0xFF0000)) >> 8);
            var high = (((key2 & 0xFF00) | ((key2 & 0xFFFFFFFF) << 16)) << 8) |
                (((((key2 >> 16) & 0xFFFF) | (key2 & 0xFF0000)) & 0xFFFFFFFFFFFFFFFF) >> 8);
            var low = (((((key2 >> 32) & 0xFFFF) & 0xFF00) |
                (((key2 >> 32) & 0xFFFFFFFF) << 16)) << 8) |
                ((((((key2 >> 32) & 0xFFFFFFFF) >> 16) & 0xFFFF) |
                ((key2 >> 32) & 0xFFFFFFFF) & 0xFF0000) >> 8);
            var descrambledKey2 = (low & 0xFFFFFFFF) | ((high & 0xFFFFFFFF) << 32);
            key1 = BinaryPrimitives.ReverseEndianness(descrambledKey1);
            key2 = BinaryPrimitives.ReverseEndianness(descrambledKey2);
        }

        Span<byte> header = stackalloc byte[16];
        BinaryPrimitives.WriteUInt64LittleEndian(header, key2);
        BinaryPrimitives.WriteUInt64LittleEndian(header[8..], key1);
        for (var i = 0; i < 16; i++) buffer[i] ^= header[i];
        EncryptBlock(buffer[..16], header);
        if (buffer.Length > 16) Rc4(buffer);
        Descramble(buffer[..16]);
    }

    private static void EncryptBlock(Span<byte> state, ReadOnlySpan<byte> seed)
    {
        var tables = PetitPlanetTables.Instance;
        var box = tables["aesSBox"];
        Span<byte> roundKeys = stackalloc byte[176];
        ExpandRoundKeys(roundKeys, seed, box);
        XorRound(state, roundKeys, 0);
        ReadOnlySpan<byte> shift = [0, 5, 10, 15, 4, 9, 14, 3, 8, 13, 2, 7, 12, 1, 6, 11];
        Span<byte> temp = stackalloc byte[16];
        for (var round = 1; round <= 10; round++)
        {
            for (var i = 0; i < 16; i++) state[i] ^= box[state[i]];
            state.CopyTo(temp);
            for (var i = 0; i < 16; i++) state[i] = temp[shift[i]];
            if (round != 10)
            {
                for (var offset = 0; offset < 16; offset += 4)
                {
                    var a = state[offset]; var b = state[offset + 1];
                    var c = state[offset + 2]; var d = state[offset + 3];
                    state[offset] = (byte)(Twice(a) ^ Twice(b) ^ b ^ c ^ d);
                    state[offset + 1] = (byte)(Twice(b) ^ Twice(c) ^ c ^ d ^ a);
                    state[offset + 2] = (byte)(Twice(c) ^ Twice(d) ^ d ^ a ^ b);
                    state[offset + 3] = (byte)(Twice(d) ^ Twice(a) ^ a ^ b ^ c);
                }
            }

            XorRound(state, roundKeys, round);
        }
    }

    private static void ExpandRoundKeys(Span<byte> keys, ReadOnlySpan<byte> seed, ReadOnlySpan<byte> box)
    {
        var shift = PetitPlanetTables.Instance["aesShift"];
        for (var i = 0; i < 16; i++) keys[i] = seed[shift[i]];
        ReadOnlySpan<byte> powers = [1, 2, 4, 8, 16, 32, 64, 128, 0x1B, 0x36];
        var offset = 31;
        for (var round = 0; round < 10; round++, offset += 16)
        {
            byte a = box[keys[offset - 20]], b = box[keys[offset - 16]], d = box[keys[offset - 28]];
            var c = (byte)(box[keys[offset - 24]] ^ keys[offset - 24] ^ powers[round] ^ keys[offset - 31]);
            keys[offset - 15] = c;
            var temp = (byte)(a ^ keys[offset - 20] ^ keys[offset - 27]); keys[offset - 11] = temp;
            a = (byte)(b ^ keys[offset - 16] ^ keys[offset - 23]); keys[offset - 7] = a;
            b = (byte)(d ^ keys[offset - 28] ^ keys[offset - 19]); keys[offset - 3] = b;
            c ^= keys[offset - 30]; keys[offset - 14] = c;
            temp ^= keys[offset - 26]; keys[offset - 10] = temp;
            a ^= keys[offset - 22]; keys[offset - 6] = a;
            b ^= keys[offset - 18]; keys[offset - 2] = b;
            c ^= keys[offset - 29]; keys[offset - 13] = c;
            temp ^= keys[offset - 25]; keys[offset - 9] = temp;
            a ^= keys[offset - 21]; keys[offset - 5] = a;
            b ^= keys[offset - 17]; keys[offset - 1] = b;
            keys[offset - 12] = (byte)(c ^ keys[offset - 28]);
            keys[offset - 8] = (byte)(temp ^ keys[offset - 24]);
            keys[offset - 4] = (byte)(a ^ keys[offset - 20]);
            keys[offset] = (byte)(b ^ keys[offset - 16]);
        }
    }

    private static void XorRound(Span<byte> state, ReadOnlySpan<byte> roundKeys, int round)
    {
        for (var row = 0; row < 4; row++)
        {
            for (var column = 0; column < 4; column++)
            {
                state[row * 4 + column] ^= roundKeys[row + column * 4 + round * 16];
            }
        }
    }

    /// <summary>
    /// RC4-shaped keystream seeded from the first 8 plaintext bytes; only bytes after the fixed
    /// 16-byte prefix are transformed. The selector uses the rolling state index, as in the game.
    /// </summary>
    private static void Rc4(Span<byte> bytes)
    {
        Span<byte> state = stackalloc byte[256];
        PetitPlanetTables.Instance["rc4InitialState"].CopyTo(state);
        var j = 0;
        for (var i = 0; i < 256; i++)
        {
            j = (j + state[i] + bytes[i & 7]) & 255;
            (state[i], state[j]) = (state[j], state[i]);
        }

        j = 0;
        var x = 0;
        for (var offset = 16; offset < bytes.Length; offset++)
        {
            x = (x + 1) & 255; j = (j + state[x]) & 255;
            (state[x], state[j]) = (state[j], state[x]);
            var key = state[(state[x] + state[j]) & 255];
            bytes[offset] = (bytes[(x & 7) + 8] % 3) switch
            {
                0 => (byte)(bytes[offset] ^ key),
                1 => unchecked((byte)(bytes[offset] - key)),
                _ => unchecked((byte)(bytes[offset] + key)),
            };
        }
    }

    private static void Descramble(Span<byte> bytes)
    {
        var tables = PetitPlanetTables.Instance;
        var shift = tables["shiftRow"]; var key = tables["key"];
        var factors = tables["multipliers"]; var box = tables["sBox"];
        Span<byte> temp = stackalloc byte[16];
        for (var round = 0; round < 3; round++)
        {
            for (var i = 0; i < 16; i++)
            {
                temp[i] = (byte)(key[i & 7] ^
                    box[(i & 3) * 256 + Multiply(factors[i & 7], bytes[shift[(2 - round) * 16 + i]])]);
            }

            temp.CopyTo(bytes);
        }
    }

    private static byte Twice(byte value) => (byte)((value << 1) ^ ((value & 128) == 0 ? 0 : 0x1B));

    private static byte Multiply(byte a, byte b)
    {
        byte result = 0;
        while (b != 0)
        {
            if ((b & 1) != 0) result ^= a;
            a = Twice(a);
            b >>= 1;
        }
        return result;
    }
}
