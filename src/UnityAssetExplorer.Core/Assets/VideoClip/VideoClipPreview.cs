using UnityAssetExplorer.Core.Diagnostics;
using UnityAssetExplorer.Core.IO.Cache;
using UnityAssetExplorer.Core.Preview;
using UnityAssetExplorer.Core.Session;

namespace UnityAssetExplorer.Core.Assets.VideoClip;

/// <summary>
/// Extracts the original MP4/container bytes into a session-owned physical file for the host's
/// media player. Unity VideoClips are normally standard MP4 and do not need transcoding.
/// </summary>
public sealed class VideoClipPreview : IAssetPreviewProvider
{
    public int ClassId => (int)Formats.SerializedFile.ClassId.VideoClip;

    public AssetPreview Create(AssetPreviewContext context, AssetEntry entry)
    {
        context.CancellationToken.ThrowIfCancellationRequested();
        var view = VideoClipView.Read(entry, context.CancellationToken);
        var extension = view.Extension;
        if (!view.HasData)
        {
            return context.Text(writer =>
            {
                writer.WriteLine("VideoClip: " + view.Name);
                writer.WriteLine("Original path: " + view.OriginalPath);
                writer.WriteLine("Payload: missing external resource '" + view.MissingExternalSource + "'.");
            }, "Video metadata");
        }

        if (view.DataLength > TempCache.MaxSingleCacheFileBytes)
        {
            throw new SystemCapacityException(
                $"Video preview payload is {view.DataLength} bytes; one cache file is limited to {TempCache.MaxSingleCacheFileBytes} bytes (16 TB).");
        }

        var file = context.Cache.CreateFile("video-preview", extension);
        try
        {
            context.ReportProgress(new PreviewProgress("Extracting video", 0.2));
            var bytes = view.Export(file.Path, context.CancellationToken);
            context.ReportProgress(new PreviewProgress("Video ready", 1));
            return AssetPreview.VideoPreview(new VideoPreviewData(view.Name, extension, file),
                $"{view.Name} · {bytes} bytes · {extension}");
        }
        catch
        {
            file.Dispose();
            throw;
        }
    }
}
