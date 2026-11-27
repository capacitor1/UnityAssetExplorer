using UnityAssetExplorer.Core.Session;

namespace UnityAssetExplorer.Core.Preview;

/// <summary>Preview preparation belongs beside the resource type; the UI only renders its output.</summary>
public interface IAssetPreviewProvider
{
    int ClassId { get; }
    AssetPreview Create(AssetPreviewContext context, AssetEntry entry);
}
