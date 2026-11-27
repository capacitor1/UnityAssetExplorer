// Protocol constants: AnimeStudio/Crypto/CryptoHelper.cs (MIT). See THIRD-PARTY-NOTICES.md.
using System.Collections.Frozen;

namespace UnityAssetExplorer.Core.Games.Genshin.Crypto;

/// <summary>Private immutable protocol tables loaded from the plugin's embedded data.</summary>
internal sealed class Blb3Tables
{
    private readonly FrozenDictionary<string, byte[]> _tables;
    internal static Blb3Tables Instance { get; } = Load();
    private Blb3Tables(FrozenDictionary<string, byte[]> tables) => _tables = tables;
    internal ReadOnlySpan<byte> this[string name] => _tables[name];

    private static Blb3Tables Load()
    {
        using var json = ProtocolTableLoader.Open(typeof(Blb3Tables),
            "UnityAssetExplorer.Core.Games.Genshin.Data.Blb3Tables.json");
        var tables = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var (name, expected) in new (string, int)[] { ("aesSBox", 256), ("aesShift", 16),
            ("rc4InitialState", 256), ("sBox", 1024), ("shiftRow", 48), ("key", 8), ("multipliers", 8) })
        {
            tables.Add(name, ProtocolTableLoader.ReadHex(json.RootElement, name, expected));
        }
        return new(tables.ToFrozenDictionary(StringComparer.Ordinal));
    }
}
