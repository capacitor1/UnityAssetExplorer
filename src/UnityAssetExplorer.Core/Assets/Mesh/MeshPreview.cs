using UnityAssetExplorer.Core.Preview;
using UnityAssetExplorer.Core.Session;

namespace UnityAssetExplorer.Core.Assets.Mesh;

/// <summary>Static 3D preview of a standalone Mesh; geometry is prepared off the UI thread.</summary>
public sealed class MeshPreview : IAssetPreviewProvider
{
    public int ClassId => (int)Formats.SerializedFile.ClassId.Mesh;

    public AssetPreview Create(AssetPreviewContext context, AssetEntry entry)
    {
        var scene = ModelPreviewBuilder.FromMesh(entry, context.Progress, context.CancellationToken);
        return AssetPreview.ModelPreview(scene, $"{entry.Name} · {entry.TypeName}");
    }
}
