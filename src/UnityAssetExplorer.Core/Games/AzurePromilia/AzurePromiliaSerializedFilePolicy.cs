using UnityAssetExplorer.Core.Formats.SerializedFile;
using UnityAssetExplorer.Core.IO;

namespace UnityAssetExplorer.Core.Games.AzurePromilia;

/// <summary>
/// Azure Promilia SerializedFiles carry an empty version/revision ("0.0.0"), which Unity viewers
/// cannot map to a format version. Declaring the release engine version lets the standard reader
/// apply the correct field layout; nothing else is overridden.
/// </summary>
internal sealed class AzurePromiliaSerializedFilePolicy : ISerializedFilePolicy
{
    public string Name => "enc.azurepromilia.serialized";

    public SerializedFileReadOptions GetOptions(IRandomAccessSource source, string? unityVersionHint)
        => SerializedFileReadOptions.Default with { UnityVersionOverride = AzurePromiliaPlugin.StrippedUnityVersion };
}
