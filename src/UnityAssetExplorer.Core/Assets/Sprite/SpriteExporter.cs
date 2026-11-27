using UnityAssetExplorer.Core.Assets.Texture2D;
using UnityAssetExplorer.Core.Diagnostics;
using UnityAssetExplorer.Core.Export;
using UnityAssetExplorer.Core.Formats.SerializedFile;
using UnityAssetExplorer.Core.Session;

namespace UnityAssetExplorer.Core.Assets.Sprite;

/// <summary>
/// Writes PNG using atlas-priority render data, packed restoration, optional split alpha and Tight geometry.
/// </summary>
public sealed class SpriteExporter : IAssetExporter, IAssetExportPathProvider
{
    public int ClassId => (int)Formats.SerializedFile.ClassId.Sprite;

    public string TypeName => "Sprite";

    public IReadOnlyList<ExportPathClaim> GetExportPaths(AssetExportContext context, AssetEntry entry)
        => [new(context.SuggestPath(entry, ".png", entry.File.Index.ReadObjectName(entry.Info, context.CancellationToken)))];

    public ExportResult Export(AssetExportContext context, AssetEntry entry)
    {
        try
        {
            var result = SpriteImageBuilder.Build(context, entry);
            var image = result.Image;
            var write = context.Write(entry, ".png",
                path => PngWriter.Write(path, image.Pixels, image.Width, image.Height), result.Name);
            return ExportResult.FromWrite(entry, write);
        }
        catch (Exception ex) when (ex is InvalidDataException or NotSupportedException or FileNotFoundException)
        {
            context.Diagnostics.Add(new(DiagnosticSeverity.Error, $"Sprite render data is invalid or unavailable: {ex.Message}", entry.File.DisplayPath,
                entry.Info.DataOffset, entry.PathId, ex));
            throw;
        }
    }
}
