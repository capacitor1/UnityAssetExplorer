// Class-id encoding/player-layout semantics: AnimeStudio/SerializedFile.cs (MIT).
using System.Buffers.Binary;
using System.Collections.Frozen;
using UnityAssetExplorer.Core.Formats.SerializedFile;
using UnityAssetExplorer.Core.IO;

namespace UnityAssetExplorer.Core.Games.Genshin;

internal sealed class GenshinSerializedFilePolicy : ISerializedFilePolicy
{
    /// <summary>Private GI Live class id for the name-map object read by <c>HoyoIndexObjectEnricher</c>.</summary>
    internal const int IndexObjectClassId = 1210;

    public string Name => "gi-live.serialized-file";
    public SerializedFileReadOptions GetOptions(IRandomAccessSource source, string? unityVersionHint)
    {
        // Preserve the raw value in the index. The layout override only removes editor fields on player assets.
        return new()
        {
            ClassIdDecoder = new ClassCodec(), NoTargetPlatformOverride = 19,
            // The reference supplies names only for LOD types, not readers. They remain Raw;
            // neither private class is aliased to Unity's LODGroup layout or semantics.
            TypeNames = new Dictionary<int, string>
            {
                [1204] = "MiHoYoLodLoader", [1206] = "MiHoYoLodMeshGroup",
                [1208] = "MiHoYoBinData", [IndexObjectClassId] = "IndexObject",
            }.ToFrozenDictionary(),
            LeadingNamedTypes = new HashSet<int> { IndexObjectClassId }.ToFrozenSet(),
        };
    }
    private sealed class ClassCodec : IClassIdDecoder
    {
        public string Name => "gi-live.reserved-class-id";
        public int Decode(int value, SerializedFileHeader header)
            => header.Reserved[0] == 0 ? value : unchecked((int)(BinaryPrimitives.ReverseEndianness((uint)value) ^ 0x23746FBEu) - 3);
    }
}
