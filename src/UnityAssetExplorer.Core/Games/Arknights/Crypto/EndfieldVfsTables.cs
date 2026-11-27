// VFS protocol constants: AnimeStudio/Crypto/CryptoHelper.cs + VFSUtils.cs (MIT).
using UnityAssetExplorer.Core.Games.Genshin.Crypto;

namespace UnityAssetExplorer.Core.Games.Arknights.Crypto;

/// <summary>Immutable VFS keys for the explicitly selected Arknights: Endfield live plugin.</summary>
internal sealed class EndfieldVfsTables
{
    internal static EndfieldVfsTables Instance { get; } = Load();

    private readonly byte[] _aesSBox;
    private readonly byte[] _aesKey;
    private readonly byte[] _aesIv;

    private EndfieldVfsTables(byte[] aesSBox, byte[] aesKey, byte[] aesIv, ulong xorKey)
    {
        _aesSBox = aesSBox;
        _aesKey = aesKey;
        _aesIv = aesIv;
        XorKey = xorKey;
    }

    // Read-only views: the arrays stay private, so no caller can mutate a protocol table.
    internal ReadOnlySpan<byte> AesSBox => _aesSBox;
    internal ReadOnlySpan<byte> AesKey => _aesKey;
    internal ReadOnlySpan<byte> AesIv => _aesIv;
    internal ulong XorKey { get; }

    private static EndfieldVfsTables Load()
    {
        using var json = ProtocolTableLoader.Open(typeof(EndfieldVfsTables),
            "UnityAssetExplorer.Core.Games.Arknights.Data.EndfieldVfsTables.json");
        var root = json.RootElement;
        var sbox = ProtocolTableLoader.ReadHex(root, "aesSBox", 256);
        var key = ProtocolTableLoader.ReadHex(root, "aesKey", 16);
        var iv = ProtocolTableLoader.ReadHex(root, "aesIv", 16);
        var xorKey = ProtocolTableLoader.ReadHexUInt64(root, "xorKey");
        return new(sbox, key, iv, xorKey);
    }
}
