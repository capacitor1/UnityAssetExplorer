// Private class names shared with GI Live: AnimeStudio/ClassIDType.cs and SerializedFile.cs (MIT).
using System.Collections.Frozen;
using UnityAssetExplorer.Core.Formats.SerializedFile;
using UnityAssetExplorer.Core.IO;

namespace UnityAssetExplorer.Core.Games.PetitPlanet;

/// <summary>
/// Petit Planet serialized files use the stock class-id encoding; only the private HoYoverse
/// resource class ids need explicit names when a player build strips its TypeTrees.
/// </summary>
internal sealed class PetitPlanetSerializedFilePolicy : ISerializedFilePolicy
{
    internal const int IndexObjectClassId = 1210;

    public string Name => "hoyo.petitplanet.serialized-file";

    public SerializedFileReadOptions GetOptions(IRandomAccessSource source, string? unityVersionHint)
        => new()
        {
            // AnimeStudio forces NoTarget serialized files of the mhy game group to desktop.
            // Petit Planet's player data therefore has no editor extension despite platform -2.
            NoTargetPlatformOverride = 19,
            TypeNames = new Dictionary<int, string>
            {
                [1204] = "MiHoYoLodLoader", [1206] = "MiHoYoLodMeshGroup",
                [1208] = "MiHoYoBinData", [IndexObjectClassId] = "IndexObject",
            }.ToFrozenDictionary(),
            LeadingNamedTypes = new HashSet<int> { IndexObjectClassId }.ToFrozenSet(),
        };
}
