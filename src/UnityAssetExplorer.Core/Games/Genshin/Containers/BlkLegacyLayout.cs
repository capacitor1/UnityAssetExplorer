// Legacy GI Live blk header/pad: AnimeStudio/Crypto/BlkUtils.cs (MIT).
using System.Buffers.Binary;
using UnityAssetExplorer.Core.Games.Genshin.Crypto;
using UnityAssetExplorer.Core.IO;

namespace UnityAssetExplorer.Core.Games.Genshin.Containers;

internal sealed record BlkLegacyLayout(long DataOffset, byte[] XorPad, int KeySize, int SeedSize);

internal static class BlkLegacyLayoutReader
{
    private const int PadSize = 0x1000;

    internal static bool HasSignature(IRandomAccessSource source)
    {
        if (source.Length < 4) return false;
        Span<byte> signature = stackalloc byte[4];
        source.ReadExactly(0, signature);
        return signature.SequenceEqual("blk\0"u8);
    }

    internal static BlkLegacyLayout Read(IRandomAccessSource source, CancellationToken cancellationToken = default)
    {
        if (!HasSignature(source)) throw new InvalidDataException("Not a legacy GI Live blk container.");
        if (source.Length < 10) throw new InvalidDataException("Legacy GI Live blk header is truncated.");

        Span<byte> value = stackalloc byte[8];
        source.ReadExactly(4, value[..4]);
        var keySize = BinaryPrimitives.ReadInt32LittleEndian(value[..4]);
        if (keySize < 16 || keySize > (source.Length - 10) / 2)
            throw new InvalidDataException($"Legacy GI Live blk key size {keySize} is invalid for the source length.");

        var key = new byte[keySize];
        source.ReadExactly(8, key);
        var seedSizeOffset = checked(8L + keySize + keySize);
        source.ReadExactly(seedSizeOffset, value[..2]);
        var seedSize = BinaryPrimitives.ReadInt16LittleEndian(value[..2]);
        var dataOffset = checked(seedSizeOffset + 2);
        if (seedSize < 0 || seedSize > source.Length - dataOffset || (seedSize & 7) != 0)
            throw new InvalidDataException($"Legacy GI Live blk seed size {seedSize} is invalid.");

        // The key transform only consumes the first 16 bytes; copy just that schedule window.
        Span<byte> firstKey = stackalloc byte[16];
        key.AsSpan(0, 16).CopyTo(firstKey);
        var tables = GenshinLiveLegacyTables.Instance;
        var box = tables["sBox"];
        for (var i = 0; i < 16; i++) firstKey[i] = box[(i % 4 * 0x100) | firstKey[i]];

        var roundKeys = tables["expansionKey"];
        StandardAesInverse.Decrypt(firstKey, roundKeys);
        var initVector = tables["initVector"];
        for (var i = 0; i < 16; i++) firstKey[i] ^= initVector[i];

        ulong keySeed = ulong.MaxValue;
        Span<byte> seedBytes = stackalloc byte[8];
        for (var i = 0; i < seedSize; i += 8)
        {
            cancellationToken.ThrowIfCancellationRequested();
            source.ReadExactly(dataOffset + i, seedBytes);
            keySeed ^= BinaryPrimitives.ReadUInt64LittleEndian(seedBytes);
        }

        var keyLow = BinaryPrimitives.ReadUInt64LittleEndian(key.AsSpan(0, 8));
        var keyHigh = BinaryPrimitives.ReadUInt64LittleEndian(key.AsSpan(8, 8));
        var seed = keyLow ^ keyHigh ^ keySeed ^ tables.InitSeed;

        var random = new Mt19937_64(seed);
        var pad = new byte[PadSize];
        for (var i = 0; i < PadSize; i += 8)
            BinaryPrimitives.WriteUInt64LittleEndian(pad.AsSpan(i, 8), random.Next());

        return new(dataOffset, pad, keySize, seedSize);
    }
}

