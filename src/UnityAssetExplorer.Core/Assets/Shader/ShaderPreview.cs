using UnityAssetExplorer.Core.Preview;
using UnityAssetExplorer.Core.Session;

namespace UnityAssetExplorer.Core.Assets.Shader;

public sealed class ShaderPreview : IAssetPreviewProvider
{
    public int ClassId => (int)Formats.SerializedFile.ClassId.Shader;
    public AssetPreview Create(AssetPreviewContext context, AssetEntry entry)
    {
        var shader = ShaderView.Read(entry, cancellationToken: context.CancellationToken);
        return context.Text(writer => shader.WriteText(writer, context.Disassembler, context.Cache,
            context.Diagnostics, entry.PathId, context.CancellationToken), $"Shader: {shader.Name}");
    }
}
