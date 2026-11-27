using UnityAssetExplorer.Core.Export;
using UnityAssetExplorer.Core.Session;

namespace UnityAssetExplorer.Core.Assets.Shader;

/// <summary>Reconstructs ShaderLab text, using an injected backend for Direct3D bytecode.</summary>
public sealed class ShaderExporter(IShaderProgramDisassembler? disassembler = null) : IAssetExporter, IAssetExportPathProvider
{
    public int ClassId => (int)Formats.SerializedFile.ClassId.Shader;
    public string TypeName => "Shader";

    public IReadOnlyList<ExportPathClaim> GetExportPaths(AssetExportContext context, AssetEntry entry)
        // The top-level serializer name is empty for some shader variants (e.g. Endfield); the
        // parsed-form name is the authoritative one used by ShaderView. Read it without a full
        // parse so planning and Export() produce the same declared path.
        => [new(context.SuggestPath(entry, ".shader",
            ShaderView.ReadName(entry, cancellationToken: context.CancellationToken)))];

    public ExportResult Export(AssetExportContext context, AssetEntry entry)
    {
        var view = ShaderView.Read(entry, cancellationToken: context.CancellationToken);
        var write = context.Write(entry, ".shader", path => view.ExportText(path, disassembler,
            context.Cache, context.Diagnostics, entry.PathId, context.CancellationToken), view.Name);
        return ExportResult.FromWrite(entry, write);
    }
}
