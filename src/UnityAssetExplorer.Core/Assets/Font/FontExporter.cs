using UnityAssetExplorer.Core.Assets.Common;
using UnityAssetExplorer.Core.Assets.Texture2D;
using UnityAssetExplorer.Core.Export;
using UnityAssetExplorer.Core.Formats.SerializedFile;
using UnityAssetExplorer.Core.Session;

namespace UnityAssetExplorer.Core.Assets.Font;

/// <summary>
/// Exports an embedded TrueType/OpenType payload, or a custom bitmap font as its atlas PNG plus
/// serialized glyph metrics (JSON). The latter has no font program to write.
/// </summary>
public sealed class FontExporter : IAssetExporter, IAssetExportPathProvider
{
    public int ClassId => (int)Formats.SerializedFile.ClassId.Font;

    public string TypeName => "Font";

    public IReadOnlyList<ExportPathClaim> GetExportPaths(AssetExportContext context, AssetEntry entry)
    {
        var view = FontView.Read(entry, context.CancellationToken);
        if (view.HasEmbeddedData)
        {
            return [new(context.SuggestPath(entry, view.Extension, view.Name))];
        }

        if (!view.IsBitmap)
        {
            throw new EmptyAssetException($"Font '{view.Name}' has no embedded data or glyph atlas.");
        }

        var claims = new List<ExportPathClaim>(2)
        {
            new(context.SuggestPath(entry, ".json", view.Name)),
        };
        if (FontAtlas.TryResolve(context.Catalog, entry.File, view) is not null)
        {
            claims.Add(new(context.SuggestPath(entry, ".png", view.Name)));
        }
        return claims;
    }

    public ExportResult Export(AssetExportContext context, AssetEntry entry)
    {
        var view = FontView.Read(entry);
        if (view.HasEmbeddedData)
        {
            var write = context.Write(
                entry,
                view.Extension,
                path => view.Export(path, context.CancellationToken),
                view.Name);
            return ExportResult.FromWrite(entry, write);
        }

        if (!view.IsBitmap)
        {
            throw new EmptyAssetException($"Font '{view.Name}' has no embedded data or glyph atlas.");
        }

        var atlasEntry = FontAtlas.TryResolve(context.Catalog, entry.File, view);
        var atlasFile = atlasEntry is null
            ? null
            : AssetExportContext.SuggestAssetName(entry, ".png", view.Name) + ".png";
        var json = context.Write(
            entry,
            ".json",
            path => FontBitmapWriter.WriteJson(path, view, atlasFile),
            view.Name);
        if (atlasEntry is not null)
        {
            var atlas = Texture2DView.Read(atlasEntry);
            context.Write(entry, ".png", atlas.ExportPng, view.Name);
        }
        return ExportResult.FromWrite(entry, json);
    }
}
