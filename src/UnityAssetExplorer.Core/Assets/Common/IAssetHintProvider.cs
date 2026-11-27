using UnityAssetExplorer.Core.Formats.SerializedFile;

namespace UnityAssetExplorer.Core.Assets.Common;

/// <summary>Maps immutable serialized type metadata to explicit layout facts, not game identities.</summary>
public interface IAssetHintProvider
{
    string Name { get; }
    AssetHints GetHints(SerializedType type, AssetHints defaults);
}
