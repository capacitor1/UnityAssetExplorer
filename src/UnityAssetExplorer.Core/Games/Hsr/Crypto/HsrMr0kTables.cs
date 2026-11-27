// Mr0k/AES constants and protocol: AnimeStudio/Crypto/{CryptoHelper,Mr0kUtils,AES}.cs (MIT).
// See licenses/THIRD-PARTY-NOTICES.md. The tables stay in an embedded data file.
using UnityAssetExplorer.Core.Games.Genshin.Crypto;

namespace UnityAssetExplorer.Core.Games.Hsr.Crypto;

/// <summary>Immutable Mr0k keys for the explicitly selected Honkai: Star Rail plugin.</summary>
internal sealed class HsrMr0kTables
{
    internal static HsrMr0kTables Instance { get; } = Load();

    private readonly byte[] _blockKey;
    private readonly byte[] _expansionKey;
    private readonly byte[] _initVector;

    private HsrMr0kTables(byte[] blockKey, byte[] expansionKey, byte[] initVector)
    {
        _blockKey = blockKey;
        _expansionKey = expansionKey;
        _initVector = initVector;
    }

    // Read-only views: the arrays stay private, so no caller can mutate a protocol table.
    internal ReadOnlySpan<byte> BlockKey => _blockKey;
    internal ReadOnlySpan<byte> ExpansionKey => _expansionKey;
    internal ReadOnlySpan<byte> InitVector => _initVector;

    private static HsrMr0kTables Load()
    {
        using var json = ProtocolTableLoader.Open(typeof(HsrMr0kTables),
            "UnityAssetExplorer.Core.Games.Hsr.Data.HsrMr0kTables.json");
        var root = json.RootElement;
        var blockKey = ProtocolTableLoader.ReadHex(root, "blockKey", 0x400);
        var expansionKey = ProtocolTableLoader.ReadHex(root, "expansionKey", 0xB0);
        var initVector = ProtocolTableLoader.ReadHex(root, "initVector", 0x10);
        return new(blockKey, expansionKey, initVector);
    }
}
