// Mr0k constants and protocol: AnimeStudio/Crypto/{CryptoHelper,Mr0kUtils,AES}.cs (MIT).
// See licenses/THIRD-PARTY-NOTICES.md. The tables stay in an embedded data file.
using UnityAssetExplorer.Core.Games.Genshin.Crypto;

namespace UnityAssetExplorer.Core.Games.Bh3.Crypto;

/// <summary>Immutable Mr0k keys for the explicitly selected Honkai Impact 3rd plugin.</summary>
internal sealed class Bh3Mr0kTables
{
    internal static Bh3Mr0kTables Instance { get; } = Load();

    private readonly byte[] _blockKey;
    private readonly byte[] _sbox;
    private readonly byte[] _expansionKey;
    private readonly byte[] _initVector;

    private Bh3Mr0kTables(byte[] blockKey, byte[] sbox, byte[] expansionKey, byte[] initVector)
    {
        _blockKey = blockKey;
        _sbox = sbox;
        _expansionKey = expansionKey;
        _initVector = initVector;
    }

    // Read-only views: the arrays stay private, so no caller can mutate a protocol table.
    internal ReadOnlySpan<byte> BlockKey => _blockKey;
    internal ReadOnlySpan<byte> SBox => _sbox;
    internal ReadOnlySpan<byte> ExpansionKey => _expansionKey;
    internal ReadOnlySpan<byte> InitVector => _initVector;

    private static Bh3Mr0kTables Load()
    {
        using var json = ProtocolTableLoader.Open(typeof(Bh3Mr0kTables),
            "UnityAssetExplorer.Core.Games.Bh3.Data.Bh3Mr0kTables.json");
        var root = json.RootElement;
        var blockKey = ProtocolTableLoader.ReadHex(root, "blockKey", 0x400);
        var sbox = ProtocolTableLoader.ReadHex(root, "sbox", 0x400);
        var expansionKey = ProtocolTableLoader.ReadHex(root, "expansionKey", 0xB0);
        var initVector = ProtocolTableLoader.ReadHex(root, "initVector", 0x10);
        return new(blockKey, sbox, expansionKey, initVector);
    }
}
