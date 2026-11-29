using System.Globalization;
using UnityAssetExplorer.Core.Diagnostics;
using UnityAssetExplorer.Core.IO;
using UnityAssetExplorer.Core.IO.Cache;
using UnityAssetExplorer.Core.Preview;
using UnityAssetExplorer.Core.Session;

namespace UnityAssetExplorer.Core.Assets.AudioClip;

/// <summary>
/// Decodes the selected FSB subsound to a pinned session VFS extent for playback and draws peaks.
/// The WAV and peaks block files live in the same TempCache session as all other decoded data; a
/// transient physical file is used only while the decoder emits a seekable WAV, then removed.
/// Failure falls back to metadata with a diagnostic; no audio device is opened by Core.
/// </summary>
public sealed class AudioClipPreview : IAssetPreviewProvider
{
    public int ClassId => (int)Formats.SerializedFile.ClassId.AudioClip;

    public AssetPreview Create(AssetPreviewContext context, AssetEntry entry)
    {
        context.CancellationToken.ThrowIfCancellationRequested();
        var view = AudioClipView.Read(entry);
        var info = view.Info;

        // Payload detection performs I/O; a truncated or replaced .resS must degrade to metadata,
        // never escape as an unhandled exception outside the WAV try block.
        AudioClipPayload payload;
        try
        {
            payload = view.Payload;
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or ArgumentException or
            NotSupportedException or EndOfStreamException)
        {
            return Text(context, info, "Payload check failed: " + ex.Message);
        }

        // AAC in an ISOBMFF file is a regular MP4 stream; the WebView2 media viewer can play it
        // directly instead of decoding to WAV.
        if (payload.Kind == AudioClipPayloadKind.IsoBmff)
        {
            return Video(context, view, info, payload);
        }

        if (!payload.IsFsb)
        {
            return context.Text(writer =>
            {
                WriteMetadata(writer, info);
                writer.WriteLine(
                    $"The payload is not an FSB4/FSB5 container (detected {payload.Description}); raw payload export is available.");
            }, "Audio metadata");
        }

        var cacheKey = BuildCacheKey(entry, info);
        var wavKey = context.Cache.CreateNamedKey(cacheKey + ".wav");
        var peaksKey = context.Cache.CreateNamedKey(cacheKey + ".peaks");
        string? temporaryBase = null;
        try
        {
            IRandomAccessSource wavSource;
            AudioDecodedInfo? decoded;
            if (context.Cache.TryOpenSource(wavKey, out var cachedWav))
            {
                wavSource = cachedWav!;
                decoded = AudioClipDecoder.ReadDecodedInfo(wavSource);
                if (context.Cache.TryOpenSource(peaksKey, out var cachedPeaks))
                {
                    try
                    {
                        if (AudioClipDecoder.TryReadPeaks(cachedPeaks!, out var peaks))
                            decoded = decoded is null ? null : decoded with { PeakCount = peaks.Length / 2, Peaks = peaks };
                    }
                    finally
                    {
                        cachedPeaks!.Dispose();
                    }
                }
            }
            else
            {
                // WriteWav needs a seekable output to patch RIFF/data lengths. Use a transient file in
                // the session's media folder, then copy the finished WAV and peaks into pinned VFS
                // extents; the transient files never outlive this method.
                context.ReportProgress(new PreviewProgress("Decoding audio", 0.2));
                var temporaryDirectory = Path.Combine(context.Cache.GetMediaCacheDirectory(), "audio");
                Directory.CreateDirectory(temporaryDirectory);
                temporaryBase = Path.Combine(temporaryDirectory, cacheKey + "-" + Guid.NewGuid().ToString("N"));
                var temporaryWav = temporaryBase + ".wav";
                decoded = AudioClipDecoder.WriteWav(view, temporaryWav, cancellationToken: context.CancellationToken);
                CopyFileToCache(context.Cache, wavKey, temporaryWav, context.CancellationToken);
                CopyFileToCache(context.Cache, peaksKey, Path.ChangeExtension(temporaryWav, ".peaks"),
                    context.CancellationToken);
                context.Cache.Pin(wavKey);
                context.Cache.Pin(peaksKey);
                wavSource = context.Cache.OpenSource(wavKey);
            }

            context.CancellationToken.ThrowIfCancellationRequested();
            context.ReportProgress(new PreviewProgress("Audio ready", 1));
            return AssetPreview.AudioPreview(new AudioPreviewData(info, wavSource, decoded), Metadata(info, decoded));
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is InvalidDataException or NotSupportedException or IOException or
            ArgumentException or OverflowException or SystemCapacityException)
        {
            context.Diagnostics.Warning(
                $"AudioClip '{info.Name}' preview could not be decoded: {ex.Message}",
                entry.File.DisplayPath,
                entry.Info.DataOffset,
                ex);
            return Text(context, info, "WAV conversion failed: " + ex.Message);
        }
        finally
        {
            if (temporaryBase is not null)
            {
                TryDelete(temporaryBase + ".wav");
                TryDelete(temporaryBase + ".peaks");
            }
        }
    }

    private static void CopyFileToCache(TempCache cache, string key, string path, CancellationToken cancellationToken)
    {
        using var source = FileSource.Open(path);
        using var writer = cache.CreateWriteStream(key, expectedLength: source.Length,
            cancellationToken: cancellationToken);
        source.CopyTo(writer, cancellationToken);
    }

    /// <summary>
    /// AAC in an ISOBMFF file is a regular MP4 stream. Extract the payload to a session temp file
    /// and reuse the WebView2 media viewer instead of decoding it to WAV.
    /// </summary>
    private static AssetPreview Video(AssetPreviewContext context, AudioClipView view,
        AudioClipInfo info, AudioClipPayload payload)
    {
        if (info.Size > TempCache.MaxSingleCacheFileBytes)
        {
            throw new SystemCapacityException(
                $"Audio preview payload is {info.Size} bytes; one cache file is limited to " +
                $"{TempCache.MaxSingleCacheFileBytes} bytes (16 TB).");
        }

        var file = context.Cache.CreateFile("audio-preview", payload.Extension);
        try
        {
            context.ReportProgress(new PreviewProgress("Extracting audio", 0.2));
            var bytes = view.Export(file.Path, context.CancellationToken);
            context.ReportProgress(new PreviewProgress("Audio ready", 1));
            return AssetPreview.VideoPreview(
                new VideoPreviewData(info.Name, payload.Extension, file),
                $"{info.Name} · {info.CompressionName} · {payload.Description} · {FormatBytes(bytes)}");
        }
        catch
        {
            file.Dispose();
            throw;
        }
    }
    private static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    /// <summary>
    /// One cached WAV/peaks pair per object and subsound. The key names the exact payload (object
    /// offset and declared size) so a reopened file with different bytes never reuses a stale decode.
    /// </summary>
    private static string BuildCacheKey(AssetEntry entry, AudioClipInfo info) =>
        string.Create(CultureInfo.InvariantCulture,
            $"audio-{entry.PathId:X16}-{info.SubsoundIndex}-{entry.Info.DataOffset:X}-{info.Size:X}");

    /// <summary>
    /// Overlay text for the waveform view. The clip metadata plus the encode/decode facts: codec,
    /// encoded FSB bytes, decoded WAV bytes and sample frames. Numbers are invariant so the host can
    /// print the string unchanged.
    /// </summary>
    private static string Metadata(AudioClipInfo info, AudioDecodedInfo? decoded)
    {
        var lines = new List<string>(8)
        {
            info.Name,
            string.Create(CultureInfo.InvariantCulture,
                $"{info.CompressionName} · {info.Frequency} Hz · {info.Channels} ch · {info.BitsPerSample} bit"),
        };

        if (info.SubsoundIndex > 0)
            lines.Add(string.Create(CultureInfo.InvariantCulture, $"Subsound {info.SubsoundIndex}"));

        if (decoded is null)
        {
            lines.Add(string.Create(CultureInfo.InvariantCulture,
                $"FSB {FormatBytes(info.Size)} · {info.Length.ToString("0.###", CultureInfo.InvariantCulture)} s"));
            return string.Join('\n', lines);
        }

        lines.Add(string.Create(CultureInfo.InvariantCulture,
            $"FSB {FormatBytes(info.Size)} → WAV {FormatBytes(decoded.DataBytes)}"));
        lines.Add(string.Create(CultureInfo.InvariantCulture,
            $"{decoded.SampleCount:N0} samples · {decoded.Duration.TotalSeconds.ToString("0.###", CultureInfo.InvariantCulture)} s"));
        return string.Join('\n', lines);
    }

    private static string FormatBytes(long bytes) =>
        bytes.ToString("N0", CultureInfo.InvariantCulture) + " B";

    private static AssetPreview Text(AssetPreviewContext context, AudioClipInfo info, string message) =>
        context.Text(writer =>
        {
            WriteMetadata(writer, info);
            writer.WriteLine(message);
        }, "Audio metadata");

    private static void WriteMetadata(TextWriter writer, AudioClipInfo info)
    {
        writer.WriteLine("AudioClip: " + info.Name);
        writer.WriteLine("Channels: " + info.Channels.ToString(CultureInfo.InvariantCulture));
        writer.WriteLine("Frequency: " + info.Frequency.ToString(CultureInfo.InvariantCulture) + " Hz");
        writer.WriteLine("Bits: " + info.BitsPerSample.ToString(CultureInfo.InvariantCulture));
        writer.WriteLine("Length: " + info.Length.ToString("0.###", CultureInfo.InvariantCulture) + " s");
        writer.WriteLine("Compression: " + info.CompressionName);
        writer.WriteLine("Subsound: " + info.SubsoundIndex.ToString(CultureInfo.InvariantCulture));
        writer.WriteLine("Payload: " + info.Size.ToString(CultureInfo.InvariantCulture) + " bytes");
    }
}
