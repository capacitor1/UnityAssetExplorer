using UnityAssetExplorer.Core.Preview;
using UnityAssetExplorer.Core.Session;

namespace UnityAssetExplorer.Core.Assets.Material;

public sealed class MaterialPreview : IAssetPreviewProvider
{
    public int ClassId => (int)Formats.SerializedFile.ClassId.Material;
    public AssetPreview Create(AssetPreviewContext context, AssetEntry entry)
    {
        var material = MaterialView.Read(entry, context.CancellationToken);
        return context.Json(material.WriteJson, $"Material: {material.Info.Name}");
    }
}
