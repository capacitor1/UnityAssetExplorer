// Mersenne Twister 64-bit: AnimeStudio/Crypto/MT19937_64.cs (MIT), rewritten as a local value type.
namespace UnityAssetExplorer.Core.Games.Genshin.Crypto;

/// <summary>Single-use 64-bit Mersenne Twister used to generate the legacy blk XOR pad.</summary>
internal struct Mt19937_64
{
    private const int N = 312;
    private const int M = 156;
    private const ulong MatrixA = 0xB5026F5AA96619E9;
    private const ulong UpperMask = 0xFFFFFFFF80000000;
    private const ulong LowerMask = 0x7FFFFFFF;

    private readonly ulong[] _state;
    private int _index;

    internal Mt19937_64(ulong seed)
    {
        _state = new ulong[N];
        _index = N;
        _state[0] = seed;
        for (var i = 1; i < N; i++)
        {
            _state[i] = unchecked(6364136223846793005UL * (_state[i - 1] ^ (_state[i - 1] >> 62)) + (uint)i);
        }
    }

    internal ulong Next()
    {
        if (_index >= N)
        {
            int kk;
            for (kk = 0; kk < N - M; kk++)
            {
                var x = (_state[kk] & UpperMask) | (_state[kk + 1] & LowerMask);
                _state[kk] = _state[kk + M] ^ (x >> 1) ^ ((x & 1) != 0 ? MatrixA : 0);
            }

            for (; kk < N - 1; kk++)
            {
                var x = (_state[kk] & UpperMask) | (_state[kk + 1] & LowerMask);
                _state[kk] = _state[kk - M] ^ (x >> 1) ^ ((x & 1) != 0 ? MatrixA : 0);
            }

            var last = (_state[N - 1] & UpperMask) | (_state[0] & LowerMask);
            _state[N - 1] = _state[M - 1] ^ (last >> 1) ^ ((last & 1) != 0 ? MatrixA : 0);
            _index = 0;
        }

        var value = _state[_index++];
        value ^= (value >> 29) & 0x5555555555555555;
        value ^= (value << 17) & 0x71D67FFFEDA60000;
        value ^= (value << 37) & 0xFFF7EEE000000000;
        value ^= value >> 43;
        return value;
    }
}
