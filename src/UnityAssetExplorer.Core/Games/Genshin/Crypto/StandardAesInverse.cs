// Inverse AES round function: AnimeStudio/Crypto/AES.cs (MIT, attributed to Chris Hulbert).
// The legacy GI Live blk protocol supplies a pre-expanded AES-128 key schedule.
namespace UnityAssetExplorer.Core.Games.Genshin.Crypto;

internal static class StandardAesInverse
{
    private static readonly byte[] InverseSBox = CreateInverseSBox();
    private static readonly byte[] InverseShiftRows = [0, 13, 10, 7, 4, 1, 14, 11, 8, 5, 2, 15, 12, 9, 6, 3];

    internal static void Decrypt(Span<byte> block, ReadOnlySpan<byte> roundKeys)
    {
        if (block.Length < 16) throw new InvalidDataException("AES block must have 16 bytes.");
        if (roundKeys.Length < 176) throw new InvalidDataException("AES-128 round key schedule must have 176 bytes.");

        var state = block[..16];
        XorRoundKey(state, roundKeys, 0);
        for (var round = 0; round < 9; round++)
        {
            SubstituteInverse(state);
            ShiftRowsInverse(state);
            MixColumnsInverse(state);
            XorRoundKey(state, roundKeys, round + 1);
        }

        SubstituteInverse(state);
        ShiftRowsInverse(state);
        XorRoundKey(state, roundKeys, 10);
    }

    private static void XorRoundKey(Span<byte> state, ReadOnlySpan<byte> keys, int round)
    {
        for (var i = 0; i < 16; i++) state[i] ^= keys[i + round * 16];
    }

    private static void SubstituteInverse(Span<byte> state)
    {
        for (var i = 0; i < 16; i++) state[i] = InverseSBox[state[i]];
    }

    private static void ShiftRowsInverse(Span<byte> state)
    {
        Span<byte> copy = stackalloc byte[16];
        state.CopyTo(copy);
        for (var i = 0; i < 16; i++) state[i] = copy[InverseShiftRows[i]];
    }

    private static void MixColumnsInverse(Span<byte> state)
    {
        for (var offset = 0; offset < 16; offset += 4)
        {
            var a0 = state[offset];
            var a1 = state[offset + 1];
            var a2 = state[offset + 2];
            var a3 = state[offset + 3];
            state[offset] = (byte)(Multiply(a0, 14) ^ Multiply(a3, 9) ^ Multiply(a2, 13) ^ Multiply(a1, 11));
            state[offset + 1] = (byte)(Multiply(a1, 14) ^ Multiply(a0, 9) ^ Multiply(a3, 13) ^ Multiply(a2, 11));
            state[offset + 2] = (byte)(Multiply(a2, 14) ^ Multiply(a1, 9) ^ Multiply(a0, 13) ^ Multiply(a3, 11));
            state[offset + 3] = (byte)(Multiply(a3, 14) ^ Multiply(a2, 9) ^ Multiply(a1, 13) ^ Multiply(a0, 11));
        }
    }

    private static byte Multiply(byte a, byte b)
    {
        byte result = 0;
        while (b != 0)
        {
            if ((b & 1) != 0) result ^= a;
            a = (byte)((a << 1) ^ ((a & 0x80) != 0 ? 0x1B : 0));
            b >>= 1;
        }

        return result;
    }

    private static byte[] CreateInverseSBox()
    {
        var sbox = new byte[256];
        for (var value = 0; value < 256; value++)
        {
            var inverse = value == 0 ? (byte)0 : Power((byte)value, 254);
            sbox[value] = (byte)(inverse ^ RotateLeft(inverse, 1) ^ RotateLeft(inverse, 2) ^
                RotateLeft(inverse, 3) ^ RotateLeft(inverse, 4) ^ 0x63);
        }

        var inverseBox = new byte[256];
        for (var i = 0; i < 256; i++) inverseBox[sbox[i]] = (byte)i;
        return inverseBox;
    }

    private static byte Power(byte value, int exponent)
    {
        byte result = 1;
        while (exponent != 0)
        {
            if ((exponent & 1) != 0) result = Multiply(result, value);
            value = Multiply(value, value);
            exponent >>= 1;
        }

        return result;
    }

    private static byte RotateLeft(byte value, int count) => (byte)((value << count) | (value >> (8 - count)));
}
