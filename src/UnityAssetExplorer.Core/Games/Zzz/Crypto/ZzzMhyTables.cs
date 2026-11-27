// Protocol tables: AnimeStudio/Crypto/CryptoHelper.cs (MIT). See THIRD-PARTY-NOTICES.md.
using System.Collections.Frozen;
using UnityAssetExplorer.Core.Games.Genshin.Crypto;

namespace UnityAssetExplorer.Core.Games.Zzz.Crypto;

/// <summary>
/// Immutable mhynewec/RC4 tables. They are only used by the explicitly selected
/// <c>hoyo.zzz</c> plugin and never by another container.
/// </summary>
internal sealed class ZzzMhyTables
{
    internal static ZzzMhyTables Instance { get; } = Load();

    private readonly FrozenDictionary<string, byte[]> _tables;

    private ZzzMhyTables(FrozenDictionary<string, byte[]> tables) => _tables = tables;

    internal ReadOnlySpan<byte> this[string name] => _tables[name];

    private static ZzzMhyTables Load()
    {
        using var json = ProtocolTableLoader.Open(typeof(ZzzMhyTables),
            "UnityAssetExplorer.Core.Games.Zzz.Data.ZzzMhyTables.json");
        var tables = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var (name, expected) in new (string, int)[]
                 {
                     ("sBox", 1024), ("mhyShiftRow", 48), ("mhyKey", 8), ("mhyMul", 8),
                     ("rc4Key", 256),
                 })
        {
            tables.Add(name, ProtocolTableLoader.ReadHex(json.RootElement, name, expected));
        }

        return new(tables.ToFrozenDictionary(StringComparer.Ordinal));
    }
}
