// Protocol constants: AnimeStudio/Crypto/CryptoHelper.cs (MIT). See THIRD-PARTY-NOTICES.md.
using System.Collections.Frozen;
using UnityAssetExplorer.Core.Games.Genshin.Crypto;

namespace UnityAssetExplorer.Core.Games.PetitPlanet.Crypto;

/// <summary>Private immutable Petit Planet protocol tables loaded from the plugin's embedded data.</summary>
internal sealed class PetitPlanetTables
{
    private readonly FrozenDictionary<string, byte[]> _tables;
    internal static PetitPlanetTables Instance { get; } = Load();
    private PetitPlanetTables(FrozenDictionary<string, byte[]> tables) => _tables = tables;
    internal ReadOnlySpan<byte> this[string name] => _tables[name];

    private static PetitPlanetTables Load()
    {
        using var json = ProtocolTableLoader.Open(typeof(PetitPlanetTables),
            "UnityAssetExplorer.Core.Games.PetitPlanet.Data.PetitPlanetTables.json");
        var tables = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var (name, expected) in new (string, int)[] { ("aesSBox", 256), ("aesShift", 16),
            ("rc4InitialState", 256), ("sBox", 1024), ("shiftRow", 48), ("key", 8), ("multipliers", 8) })
        {
            tables.Add(name, ProtocolTableLoader.ReadHex(json.RootElement, name, expected));
        }
        return new(tables.ToFrozenDictionary(StringComparer.Ordinal));
    }
}
