// Blb prefix semantics: AnimeStudio/Crypto/BlbUtils.cs (MIT), bespoke AES attributed to Chris Hulbert.
// Rewritten with private immutable state and fixed spans; not a standard AES/RC4 implementation.
using UnityAssetExplorer.Core.IO;

namespace UnityAssetExplorer.Core.Games.Genshin.Crypto;

internal sealed class Blb3PrefixTransform
{
    private readonly byte[] _seed;
    private readonly byte[] _roundKeys;
    private readonly Blb3Tables _tables = Blb3Tables.Instance;

    internal Blb3PrefixTransform(ReadOnlySpan<byte> seed)
    {
        if (seed.Length != 16) throw new InvalidDataException("Blb3 seed must have 16 bytes.");
        _seed = seed.ToArray();
        _roundKeys = Expand(seed);
    }

    internal IRandomAccessSource Wrap(IRandomAccessSource source)
    {
        var prefix = new byte[(int)Math.Min(128, source.Length)];
        source.ReadExactly(0, prefix); Transform(prefix);
        return new PrefixOverlaySource(source, prefix);
    }

    internal void Transform(Span<byte> bytes)
    {
        if (bytes.Length > 128) bytes = bytes[..128];
        var prefixLength = Math.Min(bytes.Length, 16);
        for (var i = 0; i < prefixLength; i++) bytes[i] ^= _seed[i];
        if (bytes.Length < 16) return;
        Encrypt(bytes[..16]);
        if (bytes.Length > 16) Rc4(bytes);
        Descramble(bytes[..16]);
    }

    private byte[] Expand(ReadOnlySpan<byte> seed)
    {
        var keys = new byte[176]; var box = _tables["aesSBox"]; var shift = _tables["aesShift"];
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
        return keys;
    }

    private void Encrypt(Span<byte> state)
    {
        XorRound(state, 0);
        var box = _tables["aesSBox"];
        ReadOnlySpan<byte> shift = [0, 5, 10, 15, 4, 9, 14, 3, 8, 13, 2, 7, 12, 1, 6, 11];
        Span<byte> temp = stackalloc byte[16];
        for (var round = 1; round <= 10; round++)
        {
            for (var i = 0; i < 16; i++) state[i] ^= box[state[i]];
            state.CopyTo(temp);
            for (var i = 0; i < 16; i++) state[i] = temp[shift[i]];
            if (round != 10)
                for (var offset = 0; offset < 16; offset += 4)
                {
                    var a = state[offset]; var b = state[offset + 1]; var c = state[offset + 2]; var d = state[offset + 3];
                    state[offset] = (byte)(Twice(a) ^ Twice(b) ^ b ^ c ^ d);
                    state[offset + 1] = (byte)(Twice(b) ^ Twice(c) ^ c ^ d ^ a);
                    state[offset + 2] = (byte)(Twice(c) ^ Twice(d) ^ d ^ a ^ b);
                    state[offset + 3] = (byte)(Twice(d) ^ Twice(a) ^ a ^ b ^ c);
                }
            XorRound(state, round);
        }
    }

    private void XorRound(Span<byte> state, int round)
    {
        for (var row = 0; row < 4; row++)
            for (var column = 0; column < 4; column++) state[row * 4 + column] ^= _roundKeys[row + column * 4 + round * 16];
    }

    private void Rc4(Span<byte> bytes)
    {
        Span<byte> state = stackalloc byte[256]; _tables["rc4InitialState"].CopyTo(state);
        var j = 0;
        for (var i = 0; i < 256; i++)
        {
            j = (j + state[i] + bytes[i & 7]) & 255;
            (state[i], state[j]) = (state[j], state[i]);
        }
        j = 0; var x = 0;
        for (var offset = 16; offset < bytes.Length; offset++)
        {
            x = (x + 1) & 255; j = (j + state[x]) & 255; (state[x], state[j]) = (state[j], state[x]);
            var key = state[(state[x] + state[j]) & 255];
            bytes[offset] = (bytes[(x & 7) + 8] % 3) switch
            {
                0 => (byte)(bytes[offset] ^ key),
                1 => unchecked((byte)(bytes[offset] - key)),
                _ => unchecked((byte)(bytes[offset] + key)),
            };
        }
    }

    private void Descramble(Span<byte> bytes)
    {
        Span<byte> temp = stackalloc byte[16];
        var shift = _tables["shiftRow"]; var key = _tables["key"]; var factors = _tables["multipliers"]; var box = _tables["sBox"];
        for (var round = 0; round < 3; round++)
        {
            for (var i = 0; i < 16; i++)
                temp[i] = (byte)(key[i & 7] ^ box[(i & 3) * 256 + Multiply(factors[i & 7], bytes[shift[(2 - round) * 16 + i]])]);
            temp.CopyTo(bytes);
        }
    }

    private static byte Twice(byte value) => (byte)((value << 1) ^ ((value & 128) == 0 ? 0 : 0x1B));
    private static byte Multiply(byte a, byte b)
    {
        byte result = 0;
        while (b != 0) { if ((b & 1) != 0) result ^= a; a = Twice(a); b >>= 1; }
        return result;
    }
}
