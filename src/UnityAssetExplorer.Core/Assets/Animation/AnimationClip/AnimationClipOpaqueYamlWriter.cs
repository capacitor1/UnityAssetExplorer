using System.Buffers;
using System.Globalization;
using UnityAssetExplorer.Core.Diagnostics;
using UnityAssetExplorer.Core.IO;
using UnityAssetExplorer.Core.Session;

namespace UnityAssetExplorer.Core.Assets.Animation.AnimationClip;

/// <summary>Preserves unrepresented metadata as named YAML comments, never as substituted animation curves.</summary>
internal static class AnimationClipOpaqueYamlWriter
{
    public static void Report(DiagnosticBag diagnostics, AssetEntry entry)
        => diagnostics.Add(new(DiagnosticSeverity.Warning, "Serialized muscle/opaque metadata is retained as complete named Base64 comments and original source regions; " +
            "it is not decoded or applied to the reconstructed curves. This does not implement humanoid/engine playback.",
            entry.File.DisplayPath, entry.Info.DataOffset, entry.PathId));

    public static void Write(TextWriter writer, AnimationClipData clip, CancellationToken cancellationToken)
    {
        if (!clip.HasPreservedSerializedMetadata) return;
        writer.Write("# UAE preserved serialized metadata: opaque, not decoded or applied; these are not animation curves.\n");
        var bytes = ArrayPool<byte>.Shared.Rent(24 * 1024);
        var chars = ArrayPool<char>.Shared.Rent(32 * 1024);
        try
        {
            if (clip.Muscle?.RelativeLayout is { } relative)
            {
                Region(writer, "relative.fixedHeader", relative.FixedHeader, bytes, chars, cancellationToken);
                Region(writer, "relative.valueDeltas", relative.ValueDeltas, bytes, chars, cancellationToken);
                Region(writer, "relative.referencePose", relative.ReferencePose, bytes, chars, cancellationToken);
                Region(writer, "relative.curveBlockHeader", relative.CurveBlockHeader, bytes, chars, cancellationToken);
                for (var i = 0; i < relative.OpaqueRegions.Count; i++)
                    Region(writer, "relative.opaqueRegion." + i.ToString(CultureInfo.InvariantCulture), relative.OpaqueRegions[i], bytes, chars, cancellationToken);
            }
            if (clip.OpaqueTrailer is { } trailer)
                Region(writer, "object.opaqueTrailer", trailer, bytes, chars, cancellationToken);
            if (clip.InlineEncodedTail is { } inlineTail && inlineTail.Data.Length > 0)
                Region(writer, "inlineEncodedClip.data", inlineTail.Data, bytes, chars, cancellationToken);
            if (clip.Muscle?.QuantizedClip is { } quantized && quantized.Data.Length > 0)
                Region(writer, "quantizedClip.data", quantized.Data, bytes, chars, cancellationToken);
            if (clip.HasEncodedAnimation && clip.Muscle?.Acl is { } acl)
            {
                Region(writer, "acl.tracks", acl.Tracks, bytes, chars, cancellationToken);
                Region(writer, "acl.database", acl.Database, bytes, chars, cancellationToken);
                if (clip.StreamData?.Source is { } bulk)
                    Region(writer, "acl.databaseBulk", bulk, bytes, chars, cancellationToken);
            }
            cancellationToken.ThrowIfCancellationRequested();
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(bytes);
            ArrayPool<char>.Shared.Return(chars);
        }
    }

    private static void Region(TextWriter writer, string name, IRandomAccessSource source,
        byte[] bytes, char[] chars, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        writer.Write("# UAE opaque region: "); writer.Write(name); writer.Write("; bytes=");
        writer.Write(source.Length.ToString(CultureInfo.InvariantCulture)); writer.Write("; Base64 follows\n");
        for (long offset = 0; offset < source.Length;)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var count = (int)Math.Min(24 * 1024, source.Length - offset);
            var read = 0;
            while (read < count)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var actual = source.Read(offset + read, bytes.AsSpan(read, count - read));
                if (actual <= 0) throw new EndOfStreamException($"Opaque AnimationClip region '{name}' ended at {offset + read}.");
                if (actual > count - read) throw new InvalidDataException("Opaque AnimationClip source returned an invalid read count.");
                read += actual;
            }
            if (!Convert.TryToBase64Chars(bytes.AsSpan(0, count), chars, out var written))
                throw new InvalidOperationException("Opaque AnimationClip Base64 buffer is too small.");
            writer.Write("# "); writer.Write(chars.AsSpan(0, written)); writer.Write('\n');
            offset += count;
        }
    }
}
