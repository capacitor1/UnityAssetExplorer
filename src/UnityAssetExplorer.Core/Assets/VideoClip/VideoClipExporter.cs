using UnityAssetExplorer.Core.Diagnostics;
using UnityAssetExplorer.Core.Export;
using UnityAssetExplorer.Core.Formats.SerializedFile;
using UnityAssetExplorer.Core.Session;

namespace UnityAssetExplorer.Core.Assets.VideoClip;

/// <summary>
/// Writes the encoded video stream with the extension from <c>m_OriginalPath</c>. This mirrors
/// AnimeStudio: no transcoding, and a clip without a payload is not exported.
/// </summary>
public sealed class VideoClipExporter : IAssetExporter, IAssetExportPathProvider
{
    public int ClassId => (int)Formats.SerializedFile.ClassId.VideoClip;

    public string TypeName => "VideoClip";

    public IReadOnlyList<ExportPathClaim> GetExportPaths(AssetExportContext context, AssetEntry entry)
    {
        var view = VideoClipView.Read(entry, context.CancellationToken);
        return [new(context.SuggestPath(entry, view.Extension, view.Name))];
    }

    public ExportResult Export(AssetExportContext context, AssetEntry entry)
    {
        var view = VideoClipView.Read(entry, context.CancellationToken);
        if (view.MissingExternalSource is not null)
        {
            var message =
                $"VideoClip '{view.Name}' references missing external resource '{view.MissingExternalSource}'.";
            context.Diagnostics.Add(new Diagnostic(
                DiagnosticSeverity.Warning,
                message,
                entry.File.DisplayPath,
                entry.Info.DataOffset,
                entry.PathId));
            return ExportResult.Fail(entry, message);
        }

        if (!view.HasData)
        {
            return ExportResult.Skip(entry, $"VideoClip '{view.Name}' has no video payload.");
        }

        var write = context.Write(
            entry,
            view.Extension,
            path => view.Export(path, context.CancellationToken),
            view.Name);
        return ExportResult.FromWrite(entry, write);
    }
}
