// Protocol constants: AnimeStudio/Crypto/CryptoHelper.cs (MIT). See THIRD-PARTY-NOTICES.md.
using System.Collections.Frozen;

namespace UnityAssetExplorer.Core.Games.Genshin.Crypto;

/// <summary>
/// Immutable tables for the legacy GI Live <c>blk</c> → <c>mhy0</c> path. This is a distinct
/// protocol from Blb3 and is selected only by the GI Live plugin.
/// </summary>
internal sealed class GenshinLiveLegacyTables
{
    internal static GenshinLiveLegacyTables Instance { get; } = Load();

    private readonly FrozenDictionary<string, byte[]> _tables;

    private GenshinLiveLegacyTables(FrozenDictionary<string, byte[]> tables, ulong initSeed)
    {
        _tables = tables;
        InitSeed = initSeed;
    }

    internal ReadOnlySpan<byte> this[string name] => _tables[name];

    internal ulong InitSeed { get; }

    private static GenshinLiveLegacyTables Load()
    {
        using var json = ProtocolTableLoader.Open(typeof(GenshinLiveLegacyTables),
            "UnityAssetExplorer.Core.Games.Genshin.Data.GenshinLiveLegacyTables.json");
        var tables = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var (name, expected) in new (string, int)[]
                 {
                     ("expansionKey", 176), ("initVector", 16), ("sBox", 1024),
                     ("mhyShiftRow", 48), ("mhyKey", 8), ("mhyMul", 8),
                 })
        {
            tables.Add(name, ProtocolTableLoader.ReadHex(json.RootElement, name, expected));
        }

        var initSeed = ProtocolTableLoader.ReadHexUInt64(json.RootElement, "initSeed");
        return new(tables.ToFrozenDictionary(StringComparer.Ordinal), initSeed);
    }
}
