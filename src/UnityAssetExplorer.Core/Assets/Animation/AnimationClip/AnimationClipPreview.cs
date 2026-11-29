using UnityAssetExplorer.Core.Preview;
using UnityAssetExplorer.Core.Session;
using UnityAssetExplorer.Core.Diagnostics;
using System.Globalization;

namespace UnityAssetExplorer.Core.Assets.Animation.AnimationClip;

public sealed class AnimationClipPreview(IAclDecoder? aclDecoder = null) : IAssetPreviewProvider
{
    public int ClassId => (int)Formats.SerializedFile.ClassId.AnimationClip;
    public AssetPreview Create(AssetPreviewContext context, AssetEntry entry)
    {
        var clip = AnimationClipView.Read(entry, context.CancellationToken);
        if (clip.HasEncodedAnimation && aclDecoder is null && clip.Muscle?.AclCompressedBuffer is { HasEncodedTracks: true } compressed)
        {
            context.Diagnostics.Add(new(DiagnosticSeverity.Warning, "ACL compressed transform/float tracks have no registered decoder. Preview shows verified track metadata; complete sources are retained.",
                entry.File.DisplayPath, entry.Info.DataOffset, entry.PathId));
            return context.Text(writer =>
            {
                writer.WriteLine("AnimationClip: " + clip.Name);
                writer.WriteLine("Encoding: ACL compressed transform/float tracks — not decoded");
                writer.WriteLine("Ordinary ANIM export requires an ACL decoder; Raw/Dump remain independent.");
                writer.WriteLine("Serialized bytes consumed: " + clip.SerializedBytesConsumed.ToString(CultureInfo.InvariantCulture));
                writer.WriteLine("Transform tracks: " + compressed.OutputTrackCount.ToString(CultureInfo.InvariantCulture));
                writer.WriteLine("Transform track bytes: " + compressed.TransformTracks.Length.ToString(CultureInfo.InvariantCulture));
                writer.WriteLine("Root tracks: " + compressed.RootTrackCount.ToString(CultureInfo.InvariantCulture));
                writer.WriteLine("Float curves: " + compressed.FloatCurveCount.ToString(CultureInfo.InvariantCulture));
            }, "AnimationClip — ACL compressed, not decoded");
        }
        if (clip.HasEncodedAnimation && aclDecoder is null && clip.Muscle?.Acl is { } acl)
        {
            context.Diagnostics.Add(new(DiagnosticSeverity.Warning, "ACL animation is encoded and has no registered decoder. Preview shows verified envelope metadata, not decoded curves; complete sources are retained.",
                entry.File.DisplayPath, entry.Info.DataOffset, entry.PathId));
            return context.Text(writer =>
            {
                writer.WriteLine("AnimationClip: " + clip.Name);
                writer.WriteLine(acl.Storage switch
                {
                    AclAnimationStorage.InlineClip => "Encoding: ACL inline clip — not decoded",
                    AclAnimationStorage.UniformlySampledMhy => "Encoding: ACL MHY uniformly-sampled clip — not decoded",
                    _ => "Encoding: ACL tracks/database — not decoded",
                });
                writer.WriteLine("Ordinary ANIM export requires an ACL decoder; Raw/Dump remain independent.");
                writer.WriteLine("Serialized bytes consumed: " + clip.SerializedBytesConsumed.ToString(CultureInfo.InvariantCulture));
                writer.WriteLine("Channels: " + acl.CurveCount.ToString(CultureInfo.InvariantCulture));
                writer.WriteLine("Encoded tracks bytes: " + acl.Tracks.Length.ToString(CultureInfo.InvariantCulture));
                writer.WriteLine("Database bytes: " + acl.Database.Length.ToString(CultureInfo.InvariantCulture));
                foreach (var header in acl.TrackHeaders)
                {
                    context.CancellationToken.ThrowIfCancellationRequested();
                    writer.WriteLine(string.Create(CultureInfo.InvariantCulture,
                        $"Track version {header.Version}, type {header.TrackType}: {header.TrackCount} tracks, {header.SampleCount} samples, {header.SampleRate:R} Hz"));
                }
                if (clip.StreamData is { } stream)
                    writer.WriteLine(string.Create(CultureInfo.InvariantCulture,
                        $"Database bulk: {stream.Path} ({stream.Offset}+{stream.Size} bytes)"));
            }, "AnimationClip — ACL encoded, not decoded");
        }
        if (clip.QuantizedClip is { HasSamples: true } quantized)
        {
            context.Diagnostics.Add(new(DiagnosticSeverity.Warning, "AnimationClip quantized samples are encoded and not decoded. Preview shows the retained quantized envelope; complete sources are retained.",
                entry.File.DisplayPath, entry.Info.DataOffset, entry.PathId));
            return context.Text(writer =>
            {
                writer.WriteLine("AnimationClip: " + clip.Name);
                writer.WriteLine("Encoding: quantized clip — not decoded");
                writer.WriteLine("Ordinary ANIM export requires a quantized-clip decoder; Raw/Dump remain independent.");
                writer.WriteLine("Serialized bytes consumed: " + clip.SerializedBytesConsumed.ToString(CultureInfo.InvariantCulture));
                writer.WriteLine("Frames: " + quantized.FrameCount.ToString(CultureInfo.InvariantCulture));
                writer.WriteLine("Curves: " + quantized.CurveCount.ToString(CultureInfo.InvariantCulture));
                writer.WriteLine("Sample rate: " + quantized.SampleRate.ToString("R", CultureInfo.InvariantCulture) + " Hz");
                writer.WriteLine("Begin time: " + quantized.BeginTime.ToString("R", CultureInfo.InvariantCulture));
                writer.WriteLine("Static curves: " + quantized.NumStatic.ToString(CultureInfo.InvariantCulture));
                writer.WriteLine("Dynamic curves: " + quantized.NumDynamic.ToString(CultureInfo.InvariantCulture));
                writer.WriteLine("Quantized bytes: " + quantized.Data.Length.ToString(CultureInfo.InvariantCulture));
            }, "AnimationClip — quantized, not decoded");
        }
        var decoded = AnimationCurveDecoder.Decode(clip, aclDecoder,
            warning: message => context.Diagnostics.Warning(message, entry.File.DisplayPath, entry.Info.DataOffset),
            cancellationToken: context.CancellationToken);
        if (clip.HasPreservedSerializedMetadata) AnimationClipOpaqueYamlWriter.Report(context.Diagnostics, entry);
        return context.Text(writer => AnimationClipYamlWriter.Write(writer, decoded, owner: entry.File,
            cancellationToken: context.CancellationToken), $"AnimationClip: {clip.Name}");
    }
}
