using UnityAssetExplorer.Core.Export;
using UnityAssetExplorer.Core.Formats.SerializedFile;
using UnityAssetExplorer.Core.Session;

namespace UnityAssetExplorer.Core.Assets.AudioClip;

/// <summary>
/// Default keeps the encoded payload unchanged and names it after its real container (FSB4/FSB5,
/// ISOBMFF/MP4, WAV, Ogg, MP3 or .bin). The opt-in WAV path parses FSB4/FSB5 with Fmod5Sharp and
/// remuxes/decodes through managed code; no sound card or FMOD device is opened.
/// </summary>
public sealed class AudioClipExporter : IAssetExporter, IAssetExportPathProvider
{
    public int ClassId => (int)Formats.SerializedFile.ClassId.AudioClip;

    public string TypeName => "AudioClip";

    public IReadOnlyList<ExportPathClaim> GetExportPaths(AssetExportContext context, AssetEntry entry)
    {
        var extension = context.Options.AudioClipExportFormat switch
        {
            AudioClipExportFormat.OriginalPayload => AudioClipView.Read(entry).Payload.Extension,
            AudioClipExportFormat.Wav => ".wav",
            _ => throw new InvalidDataException(
                $"Unknown AudioClip export format '{context.Options.AudioClipExportFormat}'."),
        };
        return [new(context.SuggestPath(entry, extension))];
    }

    public ExportResult Export(AssetExportContext context, AssetEntry entry)
    {
        var view = AudioClipView.Read(entry);
        var write = context.Options.AudioClipExportFormat switch
        {
            AudioClipExportFormat.OriginalPayload =>
                context.Write(entry, view.Payload.Extension,
                    path => view.Export(path, context.CancellationToken)),
            AudioClipExportFormat.Wav =>
                context.Write(entry, ".wav", path => AudioClipDecoder.WriteWav(view, path,
                    peakCount: 0, cancellationToken: context.CancellationToken, writePeaks: false)),
            _ => throw new InvalidDataException(
                $"Unknown AudioClip export format '{context.Options.AudioClipExportFormat}'."),
        };
        return ExportResult.FromWrite(entry, write);
    }
}
