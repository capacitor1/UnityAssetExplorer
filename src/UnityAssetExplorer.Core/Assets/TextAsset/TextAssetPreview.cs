using UnityAssetExplorer.Core.Preview;
using UnityAssetExplorer.Core.Session;

namespace UnityAssetExplorer.Core.Assets.TextAsset;

public sealed class TextAssetPreview : IAssetPreviewProvider
{
    public int ClassId => (int)Formats.SerializedFile.ClassId.TextAsset;
    public AssetPreview Create(AssetPreviewContext context, AssetEntry entry)
    {
        var view = TextAssetView.Read(entry, context.CancellationToken);
        using var writer = new PreviewTextWriter(context.Cache, context.CancellationToken);
        writer.CopyFrom(view.OpenScript());
        return AssetPreview.Text(writer.Complete(), $"TextAsset — {view.ScriptLength} bytes");
    }
}
