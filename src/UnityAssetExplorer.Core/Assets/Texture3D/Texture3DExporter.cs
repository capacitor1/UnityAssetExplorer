using UnityAssetExplorer.Core.Assets.Common;
using UnityAssetExplorer.Core.Export;
using UnityAssetExplorer.Core.Session;

namespace UnityAssetExplorer.Core.Assets.Texture3D;

/// <summary>Exports a volume as DDS (default) or KTX2, preserving every mip and slice.</summary>
public sealed class Texture3DExporter : IAssetExporter, IAssetExportPathProvider
{
    public int ClassId => (int)Formats.SerializedFile.ClassId.Texture3D;

    public string TypeName => "Texture3D";

    public IReadOnlyList<ExportPathClaim> GetExportPaths(AssetExportContext context, AssetEntry entry)
        // The selected container is an export option, so claim both names without parsing the
        // volume just to plan a filename.
        => [new(context.SuggestPath(entry, ".dds")), new(context.SuggestPath(entry, ".ktx2"))];

    public ExportResult Export(AssetExportContext context, AssetEntry entry)
    {
        var view = Texture3DView.Read(entry);
        if (view.Info.Width <= 0 || view.Info.Height <= 0 || view.Info.Depth <= 0)
        {
            throw new EmptyAssetException(
                $"Texture3D '{view.Info.Name}' has no pixels " +
                $"({view.Info.Width}x{view.Info.Height}x{view.Info.Depth}).");
        }

        var format = context.Options.Texture3DExportFormat;
        var extension = format == Texture3DExportFormat.Ktx2 ? ".ktx2" : ".dds";
        var write = context.Write(entry, extension,
            path => view.Export(path, format, context.CancellationToken));
        return ExportResult.FromWrite(entry, write);
    }
}
