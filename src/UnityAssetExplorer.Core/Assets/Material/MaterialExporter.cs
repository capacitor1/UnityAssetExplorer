using UnityAssetExplorer.Core.Export;
using UnityAssetExplorer.Core.Formats.SerializedFile;
using UnityAssetExplorer.Core.Session;

namespace UnityAssetExplorer.Core.Assets.Material;

/// <summary>Exports a Material as JSON (AnimeStudio parity: Material is a JSON asset).</summary>
public sealed class MaterialExporter : IAssetExporter, IAssetExportPathProvider
{
    public int ClassId => (int)Formats.SerializedFile.ClassId.Material;

    public string TypeName => "Material";

    public IReadOnlyList<ExportPathClaim> GetExportPaths(AssetExportContext context, AssetEntry entry)
        => [new(context.SuggestPath(entry, ".json"))];

    public ExportResult Export(AssetExportContext context, AssetEntry entry)
    {
        var view = MaterialView.Read(entry);
        var write = context.Write(entry, ".json", path => view.WriteJson(path));
        return ExportResult.FromWrite(entry, write);
    }
}
