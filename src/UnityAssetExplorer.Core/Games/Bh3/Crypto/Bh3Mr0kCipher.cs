// Mr0k block transform: AnimeStudio/Crypto/Mr0kUtils.cs (MIT), with the BH3 key set.
// BH3 is the only Mr0k variant with a non-empty SBox pre-transform on key1.
using System.Buffers.Binary;

namespace UnityAssetExplorer.Core.Games.Bh3.Crypto;

internal sealed class Bh3Mr0kCipher
{
    private static ReadOnlySpan<byte> Magic => "mr0k"u8;

    private readonly Bh3Mr0kTables _tables;

    internal Bh3Mr0kCipher(Bh3Mr0kTables? tables = null) => _tables = tables ?? Bh3Mr0kTables.Instance;

    internal static bool HasMagic(ReadOnlySpan<byte> data)
        => data.Length >= 4 && data[..4].SequenceEqual(Magic);

    /// <summary>
    /// Decrypts a Mr0k envelope in place and returns the payload offset (always 0x14). The caller
    /// must treat only the returned slice as the encoded block.
    /// </summary>
    internal int DecryptInPlace(Span<byte> data)
    {
        const int PayloadOffset = 0x14;
        if (data.Length < 0x94)
            throw new InvalidDataException($"Mr0k envelope is {data.Length} bytes; at least 0x94 are required.");

        Span<byte> key1 = stackalloc byte[0x10];
        Span<byte> key2 = stackalloc byte[0x10];
        Span<byte> key3 = stackalloc byte[0x10];
        data.Slice(4, 0x10).CopyTo(key1);
        data.Slice(0x74, 0x10).CopyTo(key2);
        data.Slice(0x84, 0x10).CopyTo(key3);

        var encryptedBlockSize = Math.Min(0x10 * ((data.Length - 0x94) >> 7), 0x400);
        var initVector = _tables.InitVector;
        for (var i = 0; i < key2.Length; i++) key2[i] ^= initVector[i];

        var sbox = _tables.SBox;
        for (var i = 0; i < key1.Length; i++) key1[i] = sbox[(i % 4 * 0x100) | key1[i]];

        Bh3AesInverse.Decrypt(key1, _tables.ExpansionKey);
        Bh3AesInverse.Decrypt(key3, _tables.ExpansionKey);
        for (var i = 0; i < key1.Length; i++) key1[i] ^= key3[i];
        key1.CopyTo(data.Slice(0x84, 0x10));

        var seed1 = BinaryPrimitives.ReadUInt64LittleEndian(key2);
        var seed2 = BinaryPrimitives.ReadUInt64LittleEndian(key3);
        var seed = seed2 ^ seed1 ^ unchecked(seed1 + (ulong)data.Length - 20);
        Span<byte> seedBytes = stackalloc byte[8];
        BinaryPrimitives.WriteUInt64LittleEndian(seedBytes, seed);

        var blockKey = _tables.BlockKey;
        var encryptedBlock = data.Slice(0x94, encryptedBlockSize);
        for (var i = 0; i < encryptedBlockSize; i++)
        {
            encryptedBlock[i] ^= (byte)(seedBytes[i % seedBytes.Length] ^ blockKey[i % blockKey.Length]);
        }

        return PayloadOffset;
    }
}
