using System.Security.Cryptography;
using System.Text;

namespace UnityAssetExplorer.Core.Formats.Container.Bundle;

/// <summary>
/// Unity "CN" bundle encryption shared by several Chinese builds. The bundle header carries two
/// AES-ECB protected 16-byte records: a signature ("#$unity3dchina!@") and an info block that
/// derives two nibble substitution tables. Data blocks whose block flags include
/// <see cref="UnityCnEncryption.BlockEncryptedBit"/> are decrypted with a length-prefixed walk over
/// those tables before their normal decompression.
/// </summary>
/// <remarks>
/// This is the generic algorithm only. The AES key and the accepted signatures are the game's own
/// facts and are supplied by a game plugin; Core must not embed a game key.
/// </remarks>
public sealed class UnityCnCipher
{
    /// <summary>Block flag bit that marks an encrypted data block.</summary>
    public const ushort BlockEncryptedBit = 0x100;

    private readonly byte[] _index;
    private readonly byte[] _sub;

    private UnityCnCipher(byte[] index, byte[] sub)
    {
        _index = index;
        _sub = sub;
    }

    /// <summary>
    /// Reads the UnityCN header record at <paramref name="position"/> and derives the tables.
    /// <paramref name="key"/> is the raw 16-byte AES key from the game. <paramref name="signatures"/>
    /// are the accepted decoded signature strings; an unknown signature is rejected.
    /// </summary>
    public static UnityCnCipher Read(ReadOnlySpan<byte> data, ref int position, ReadOnlySpan<byte> key,
        ReadOnlySpan<string> signatures)
    {
        if (key.Length != 0x10)
        {
            throw new ArgumentException("UnityCN key must be exactly 16 bytes.", nameof(key));
        }

        // u32 (unknown/reserved), then info pair, then signature pair. Each pair is data + key.
        position += 4;
        var infoBytes = data.Slice(position, 0x10).ToArray();
        position += 0x10;
        var infoKey = data.Slice(position, 0x10).ToArray();
        position += 0x10;
        position += 1;
        var signatureBytes = data.Slice(position, 0x10).ToArray();
        position += 0x10;
        var signatureKey = data.Slice(position, 0x10).ToArray();
        position += 0x10;
        position += 1;

        using var aes = CreateAes(key);
        using var transform = aes.CreateEncryptor();
        DecryptXor(transform, signatureKey, signatureBytes);
        var signature = Encoding.UTF8.GetString(signatureBytes);
        var known = false;
        foreach (var candidate in signatures)
        {
            if (string.Equals(signature, candidate, StringComparison.Ordinal))
            {
                known = true;
                break;
            }
        }

        if (!known)
        {
            throw new InvalidDataException($"Unexpected UnityCN signature '{signature}'.");
        }

        DecryptXor(transform, infoKey, infoBytes);
        var nibbles = ToNibbles(infoBytes);
        var index = nibbles.AsSpan(0, 0x10).ToArray();
        var sub = new byte[0x10];
        var subBytes = nibbles.AsSpan(0x10, 0x10);
        for (var i = 0; i < subBytes.Length; i++)
        {
            sub[(i % 4 * 4) + (i / 4)] = subBytes[i];
        }

        return new UnityCnCipher(index, sub);
    }

    private static Aes CreateAes(ReadOnlySpan<byte> key)
    {
        var aes = Aes.Create();
        aes.Mode = CipherMode.ECB;
        aes.Padding = PaddingMode.None;
        aes.Key = key.ToArray();
        return aes;
    }

    private static void DecryptXor(ICryptoTransform transform, byte[] key, byte[] data)
    {
        var transformed = transform.TransformFinalBlock(key, 0, key.Length);
        for (var i = 0; i < 0x10; i++)
        {
            data[i] ^= transformed[i];
        }
    }

    private static byte[] ToNibbles(ReadOnlySpan<byte> source)
    {
        var buffer = new byte[source.Length * 2];
        for (var i = 0; i < source.Length; i++)
        {
            buffer[i * 2] = (byte)(source[i] >> 4);
            buffer[i * 2 + 1] = (byte)(source[i] & 0xF);
        }

        return buffer;
    }

    /// <summary>
    /// Decrypts one compressed block in place. <paramref name="blockIndex"/> is the block's index in
    /// the bundle's block table; it seeds the position counter exactly like the original tooling.
    /// </summary>
    public void DecryptBlock(Span<byte> block, int blockIndex)
    {
        var offset = 0;
        var index = blockIndex;
        while (offset < block.Length)
        {
            var step = DecryptChunk(block, offset, index++, block.Length - offset);
            if (step <= 0)
            {
                throw new InvalidDataException("UnityCN block decryption did not advance.");
            }

            offset += step;
        }
    }

    // One LZ4-like record: token nibbles give match length; the two middle bytes are copied.
    private int DecryptChunk(Span<byte> block, int start, int indexIn, int remaining)
    {
        var index = indexIn;
        var offset = 0;
        var current = DecryptByte(block, start, ref offset, ref index);
        var high = current >> 4;
        var low = current & 0xF;
        if (high == 0xF)
        {
            int extra;
            do
            {
                extra = DecryptByte(block, start, ref offset, ref index);
                high = checked(high + extra);
            }
            while (extra == 0xFF);
        }

        if (high > remaining - offset)
            throw new InvalidDataException("UnityCN literal run exceeds the block.");
        offset += high;
        if (offset < remaining)
        {
            if (remaining - offset < 2)
                throw new InvalidDataException("UnityCN block ends inside a match offset.");
            DecryptByte(block, start, ref offset, ref index);
            DecryptByte(block, start, ref offset, ref index);
            if (low == 0xF)
            {
                int extra;
                do
                {
                    extra = DecryptByte(block, start, ref offset, ref index);
                }
                while (extra == 0xFF);
            }
        }

        return offset;
    }

    private byte DecryptByte(Span<byte> block, int start, ref int offset, ref int index)
    {
        var at = start + offset;
        if ((uint)at >= (uint)block.Length)
            throw new InvalidDataException("UnityCN block decryption exceeded the compressed block.");
        var subtract = _sub[((index >> 2) & 3) + 4] + _sub[index & 3] + _sub[((index >> 4) & 3) + 8] +
            _sub[((byte)index >> 6) + 12];
        var low = (_index[block[at] & 0xF] - subtract) & 0xF;
        var high = 0x10 * (_index[block[at] >> 4] - subtract);
        block[at] = (byte)(low | high);
        var value = block[at];
        offset++;
        index++;
        return value;
    }
}
