namespace UnityAssetExplorer.Core.Games.Guilongchao.Crypto;

/// <summary>
/// GuiLongChao's private UnityFS block obfuscation. The archive header carries a 12-byte record
/// (<c>u32</c> + 8 payload bytes) instead of the standard 0x46-byte UnityCN record. The eight
/// payload bytes expand to sixteen nibbles which are transposed into a 16-entry rotation table;
/// there is no nibble-substitution <c>Index</c> table.
/// </summary>
/// <remarks>
/// Only the LZ4 control bytes (token, length extensions and the two match-offset bytes) are
/// rotated; literal payload bytes stay verbatim. The transform stops after a fixed number of LZ4
/// chunks at the start of every block, which is what makes the stream undecodable without the
/// archive record while leaving the rest of the block intact.
/// </remarks>
public sealed class GuilongchaoBlockCipher
{
    /// <summary>Bytes occupied by the private header record: <c>u32</c> + 8 payload bytes.</summary>
    public const int RecordSize = 12;

    /// <summary>Data-block flag bit that marks the rotated control bytes.</summary>
    public const ushort EncryptedBlockBit = 0x100;

    /// <summary>
    /// LZ4 chunks transformed at the start of each data block. Observed on every shipping bundle;
    /// chunks after this point are stored untouched.
    /// </summary>
    public const int EncryptedChunkCount = 20;

    private readonly byte[] _rotations;

    private GuilongchaoBlockCipher(byte[] rotations) => _rotations = rotations;

    /// <summary>
    /// Builds the rotation table from the eight payload bytes that follow the record's
    /// <c>u32</c>. The nibble order is transposed exactly like the UnityCN <c>Sub</c> table:
    /// <c>rot[(i % 4) * 4 + i / 4] = nibble[i]</c>.
    /// </summary>
    public static GuilongchaoBlockCipher FromRecord(ReadOnlySpan<byte> payload)
    {
        if (payload.Length < 8)
        {
            throw new InvalidDataException(
                $"GuiLongChao record payload is {payload.Length} bytes; at least 8 are required.");
        }

        Span<byte> nibbles = stackalloc byte[16];
        for (var i = 0; i < 8; i++)
        {
            nibbles[i * 2] = (byte)(payload[i] >> 4);
            nibbles[i * 2 + 1] = (byte)(payload[i] & 0xF);
        }

        var rotations = new byte[16];
        for (var i = 0; i < nibbles.Length; i++)
        {
            rotations[(i % 4 * 4) + (i / 4)] = nibbles[i];
        }

        return new GuilongchaoBlockCipher(rotations);
    }

    /// <summary>
    /// Decrypts the leading LZ4 chunks of one compressed block in place. <paramref name="blockIndex"/>
    /// is the block's position in the bundle's block table; each chunk's rotation index starts at
    /// that value and advances both per chunk and per transformed control byte.
    /// </summary>
    public void DecryptBlock(Span<byte> block, int blockIndex)
    {
        var start = 0;
        var chunk = 0;
        while (start < block.Length && chunk < EncryptedChunkCount)
        {
            var index = blockIndex + chunk;
            start += DecryptChunk(block, start, ref index, block.Length - start);
            chunk++;
        }
    }

    private int DecryptChunk(Span<byte> block, int start, ref int index, int remaining)
    {
        var offset = 0;
        var current = DecryptByte(block, start, ref offset, ref index);
        var literal = current >> 4;
        var match = current & 0xF;
        if (literal == 0xF)
        {
            int extra;
            do
            {
                extra = DecryptByte(block, start, ref offset, ref index);
                literal = checked(literal + extra);
            }
            while (extra == 0xFF);
        }

        if (literal > remaining - offset)
        {
            // The literal run is the last sequence of the block and may end exactly at its end.
            return remaining;
        }

        offset += literal;
        if (offset < remaining)
        {
            if (remaining - offset < 2)
            {
                throw new InvalidDataException("GuiLongChao block ends inside a match offset.");
            }

            DecryptByte(block, start, ref offset, ref index);
            DecryptByte(block, start, ref offset, ref index);
            if (match == 0xF)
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
        {
            throw new InvalidDataException("GuiLongChao block decryption exceeded the compressed block.");
        }

        var amount = (_rotations[((index >> 2) & 3) + 4] + _rotations[index & 3] +
            _rotations[((index >> 4) & 3) + 8] + _rotations[((byte)index >> 6) + 12]) & 7;
        if (amount != 0)
        {
            block[at] = byte.RotateLeft(block[at], amount);
        }

        var value = block[at];
        offset++;
        index++;
        return value;
    }
}
