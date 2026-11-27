using UnityAssetExplorer.Core.Assets.Common;
using UnityAssetExplorer.Core.Export;
using UnityAssetExplorer.Core.Session;

namespace UnityAssetExplorer.Core.Assets.Texture2D;

/// <summary>Exports mip 0 as PNG. The decoder always normalizes to top-down RGBA32.</summary>
public sealed class Texture2DExporter : IAssetExporter, IAssetExportPathProvider
{
    public int ClassId => (int)Formats.SerializedFile.ClassId.Texture2D;

    public string TypeName => "Texture2D";

    public IReadOnlyList<ExportPathClaim> GetExportPaths(AssetExportContext context, AssetEntry entry)
        // The header decides PNG versus HDR during export. Claim both possible names without
        // parsing the texture twice or touching its external pixel source just to plan filenames.
        => [new(context.SuggestPath(entry, ".png")), new(context.SuggestPath(entry, ".hdr"))];

    public ExportResult Export(AssetExportContext context, AssetEntry entry)
    {
        var view = Texture2DView.Read(entry);
        if (view.Info.Width <= 0 || view.Info.Height <= 0)
        {
            throw new EmptyAssetException(
                $"Texture2D '{view.Info.Name}' has no pixels ({view.Info.Width}x{view.Info.Height}).");
        }

        var write = context.Write(entry, view.ExportExtension, path => view.ExportImage(path));
        return ExportResult.FromWrite(entry, write);
    }
}
