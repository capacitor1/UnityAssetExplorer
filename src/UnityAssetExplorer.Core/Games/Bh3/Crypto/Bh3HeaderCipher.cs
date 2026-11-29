// BH3 encrypted UnityFS header stream: AnimeStudio/Crypto/XORShift128.cs (MIT).
// The legacy implementation kept static state; this port owns one state per bundle header so
// parallel unit expansion cannot interleave two seeds.
using System.Buffers.Binary;

namespace UnityAssetExplorer.Core.Games.Bh3.Crypto;

/// <summary>XORShift128 byte stream used by BH3 to encrypt the UnityFS numeric header fields.</summary>
internal sealed class Bh3HeaderCipher
{
    private const long SeedConstant = 0x61C8864E7A143579;
    private const uint Multiplier = 0x6C078965;

    private readonly byte[] _key4;
    private readonly byte[] _key8;
    private uint _x;
    private uint _y;
    private uint _z;
    private uint _w;

    internal Bh3HeaderCipher(uint seed)
    {
        _x = seed;
        _y = unchecked(Multiplier * _x + 1);
        _z = unchecked(Multiplier * _y + 1);
        _w = unchecked(Multiplier * _z + 1);
        _key4 = BitConverter.GetBytes(4L * seed - SeedConstant);
        _key8 = BitConverter.GetBytes(8L * seed - SeedConstant);
    }

    /// <summary>Decrypts the big-endian field bytes read from the bundle.</summary>
    internal uint DecryptUInt32(uint encryptedBigEndian)
    {
        Span<byte> bytes = stackalloc byte[4];
        Fill(bytes, _key4);
        return encryptedBigEndian ^ BinaryPrimitives.ReadUInt32LittleEndian(bytes);
    }

    /// <summary>Decrypts the big-endian 64-bit field bytes read from the bundle.</summary>
    internal long DecryptInt64(long encryptedBigEndian)
    {
        Span<byte> bytes = stackalloc byte[8];
        Fill(bytes, _key8);
        return encryptedBigEndian ^ BinaryPrimitives.ReadInt64LittleEndian(bytes);
    }

    private void Fill(Span<byte> destination, byte[] key)
    {
        for (var i = 0; i < destination.Length; i++)
        {
            destination[i] = key[NextUInt32() % 8];
        }
    }

    private uint NextUInt32()
    {
        var t = _x ^ (_x << 11);
        _x = _y;
        _y = _z;
        _z = _w;
        _w = unchecked(_w ^ (_w >> 19) ^ t ^ (t >> 8));
        return _w;
    }
}
