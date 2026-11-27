using UnityAssetExplorer.Core.Export;
using UnityAssetExplorer.Core.Formats.SerializedFile;
using UnityAssetExplorer.Core.Session;

namespace UnityAssetExplorer.Core.Assets.Mesh;

/// <summary>Exports OBJ (AnimeStudio-compatible handedness, groups and UVs).</summary>
public sealed class MeshExporter : IAssetExporter, IAssetExportPathProvider
{
    public int ClassId => (int)Formats.SerializedFile.ClassId.Mesh;

    public string TypeName => "Mesh";

    public IReadOnlyList<ExportPathClaim> GetExportPaths(AssetExportContext context, AssetEntry entry)
        => [new(context.SuggestPath(entry, ".obj"))];

    public ExportResult Export(AssetExportContext context, AssetEntry entry)
    {
        var view = MeshView.Read(entry, context.CancellationToken);
        var write = context.Write(entry, ".obj", path => view.ExportObj(path, cancellationToken: context.CancellationToken));
        return ExportResult.FromWrite(entry, write);
    }
}
