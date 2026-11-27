// Endfield VFS AES transform: AnimeStudio/Crypto/VFSUtils.cs (MIT), rewritten with immutable state.
namespace UnityAssetExplorer.Core.Games.Arknights.Crypto;

/// <summary>
/// Endfield VFS's custom AES-derived keystream and its sampled large-buffer decryption rule.
/// The transform only touches the caller's buffer; it owns no mutable shared state.
/// </summary>
internal sealed class VfsAesTransform
{
    private readonly byte[] _sBox;
    private readonly byte[] _roundKeys;
    private readonly byte[] _iv;
    private readonly ulong _xorKey;

    internal VfsAesTransform(ReadOnlySpan<byte> sBox, ReadOnlySpan<byte> key, ReadOnlySpan<byte> iv, ulong xorKey)
    {
        if (sBox.Length != 256 || key.Length != 16 || iv.Length != 16)
            throw new InvalidDataException("Endfield VFS AES table has an invalid length.");
        _sBox = sBox.ToArray();
        _iv = iv.ToArray();
        _xorKey = xorKey;
        _roundKeys = ExpandKey(key, _sBox);
    }

    internal static VfsAesTransform CreateDefault()
    {
        var tables = EndfieldVfsTables.Instance;
        return new(tables.AesSBox, tables.AesKey, tables.AesIv, tables.XorKey);
    }

    /// <summary>Mirrors the reference's partial decryption for buffers larger than 256 bytes.</summary>
    internal void DecryptBlock(Span<byte> buffer)
    {
        if (buffer.Length <= 256)
        {
            Decrypt(buffer);
            return;
        }

        var blocks = buffer.Length / 16;
        var step = 256 / blocks;
        if (blocks > 256) step = 1;
        Span<byte> sample = stackalloc byte[256];
        var count = Math.Min(blocks, 256);
        for (var i = 0; i < count; i++)
            buffer.Slice(i * 16, step).CopyTo(sample.Slice(i * step, step));
        Decrypt(sample);
        for (var i = 0; i < count; i++)
            sample.Slice(i * step, step).CopyTo(buffer.Slice(i * 16, step));
    }

    private void Decrypt(Span<byte> ciphertext)
    {
        Span<byte> previous = stackalloc byte[16];
        Span<byte> block = stackalloc byte[16];
        Span<byte> next = stackalloc byte[16];
        _iv.CopyTo(previous);
        for (var offset = 0; offset < ciphertext.Length; offset += 16)
        {
            var count = Math.Min(16, ciphertext.Length - offset);
            EncryptBlock(previous, block);
            for (var i = 0; i < count; i++) ciphertext[offset + i] ^= block[i];

            var shiftCount = 0;
            for (var i = 0; i < 16; i++)
            {
                var source = (byte)(_xorKey >> (shiftCount & 0x38));
                var value = (byte)(block[i] ^ (31 * i) ^ source);
                shiftCount += 8;
                value = (byte)((value >> 5) | (value << 3));
                next[i] = _sBox[value];
            }

            next.CopyTo(previous);
        }
    }

    internal ReadOnlySpan<byte> RoundKeysForTest => _roundKeys;

    internal void EncryptBlock(ReadOnlySpan<byte> plaintext, Span<byte> output)
    {
        Span<byte> state = stackalloc byte[16];
        plaintext.CopyTo(state);
        AddRoundKey(state, 0);
        for (var round = 1; round < 10; round++)
        {
            SubBytes(state);
            ShiftRows(state);
            MixColumns(state);
            AddRoundKey(state, round);
        }

        SubBytes(state);
        ShiftRows(state);
        AddRoundKey(state, 10);
        state.CopyTo(output);
    }

    private void AddRoundKey(Span<byte> state, int round)
    {
        for (var i = 0; i < 16; i++) state[i] ^= _roundKeys[round * 16 + i];
    }

    private void SubBytes(Span<byte> state)
    {
        for (var i = 0; i < 16; i++) state[i] = _sBox[state[i]];
    }

    private static void ShiftRows(Span<byte> state)
    {
        Span<byte> copy = stackalloc byte[16];
        state.CopyTo(copy);
        // Rows are four consecutive bytes; columns are the same index in each row.
        state[1] = copy[5]; state[5] = copy[9]; state[9] = copy[13]; state[13] = copy[1];
        state[2] = copy[10]; state[6] = copy[14]; state[10] = copy[2]; state[14] = copy[6];
        state[3] = copy[15]; state[7] = copy[3]; state[11] = copy[7]; state[15] = copy[11];
    }

    private static void MixColumns(Span<byte> state)
    {
        for (var offset = 0; offset < 16; offset += 4)
        {
            var a0 = state[offset];
            var a1 = state[offset + 1];
            var a2 = state[offset + 2];
            var a3 = state[offset + 3];
            var total = (byte)(a0 ^ a1 ^ a2 ^ a3);
            state[offset] ^= (byte)(total ^ XTime((byte)(a0 ^ a1)));
            state[offset + 1] ^= (byte)(total ^ XTime((byte)(a1 ^ a2)));
            state[offset + 2] ^= (byte)(total ^ XTime((byte)(a2 ^ a3)));
            state[offset + 3] ^= (byte)(total ^ XTime((byte)(a3 ^ a0)));
        }
    }

    private static byte XTime(byte value) => (byte)((value << 1) ^ ((value & 0x80) != 0 ? 0x1B : 0));

    private static byte[] ExpandKey(ReadOnlySpan<byte> key, ReadOnlySpan<byte> sBox)
    {
        var words = new byte[60][];
        for (var i = 0; i < 4; i++)
        {
            words[i] = [key[i * 4], key[i * 4 + 1], key[i * 4 + 2], key[i * 4 + 3]];
        }

        ReadOnlySpan<byte> rcon = [0x00, 0x01, 0x02, 0x04, 0x08, 0x10, 0x20, 0x40, 0x80, 0x1B, 0x36];
        var round = 1;
        for (var i = 4; i < 44; i++)
        {
            var word = words[i - 1].ToArray();
            if (i % 4 == 0)
            {
                var first = word[0];
                word[0] = word[1];
                word[1] = word[2];
                word[2] = word[3];
                word[3] = first;
                for (var j = 0; j < 4; j++) word[j] = sBox[word[j]];
                word[0] ^= rcon[round++];
            }

            var previous = words[i - 4];
            for (var j = 0; j < 4; j++) word[j] ^= previous[j];
            words[i] = word;
        }

        var roundKeys = new byte[176];
        for (var i = 0; i < 44; i++)
            words[i].CopyTo(roundKeys, i * 4);
        return roundKeys;
    }
}
