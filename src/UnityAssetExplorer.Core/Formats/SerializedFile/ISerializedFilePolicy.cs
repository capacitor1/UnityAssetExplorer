using UnityAssetExplorer.Core.IO;

namespace UnityAssetExplorer.Core.Formats.SerializedFile;

/// <summary>A named host-selected metadata policy, independent of the format reader.</summary>
public interface ISerializedFilePolicy
{
    string Name { get; }
    SerializedFileReadOptions GetOptions(IRandomAccessSource source, string? unityVersionHint);
}

/// <summary>No transformations or identity overrides are applied on the standard path.</summary>
public sealed class StandardSerializedFilePolicy : ISerializedFilePolicy
{
    public string Name => "serialized.standard";
    public SerializedFileReadOptions GetOptions(IRandomAccessSource source, string? unityVersionHint)
        => SerializedFileReadOptions.Default;
}
