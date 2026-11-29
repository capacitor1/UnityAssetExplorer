using System.Collections.Frozen;
using UnityAssetExplorer.Core.Formats.SerializedFile;
using UnityAssetExplorer.Core.IO;

namespace UnityAssetExplorer.Core.Games.Hsr;

/// <summary>HSR-private serialized type names, declared by the selected plugin rather than Core.</summary>
internal sealed class HsrSerializedFilePolicy(string name = "hoyo.hsr.serialized") : ISerializedFilePolicy
{
    private static readonly FrozenDictionary<int, string> TypeNames = new Dictionary<int, string>
    {
        [1561945121] = "RPGPointCloudGrassBlockData",
        [1561945125] = "RPGDensityMapGrassBlockData",
    }.ToFrozenDictionary();

    public string Name => name;

    public SerializedFileReadOptions GetOptions(IRandomAccessSource source, string? unityVersionHint)
        => SerializedFileReadOptions.Default with { TypeNames = TypeNames };
}
