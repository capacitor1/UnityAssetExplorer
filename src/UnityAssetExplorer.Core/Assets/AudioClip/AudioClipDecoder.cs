using System.Buffers;
using System.Buffers.Binary;
using System.Text;
using Fmod5Sharp;
using Fmod5Sharp.FmodTypes;
using NAudio.Wave;
using NAudio.Vorbis;
using UnityAssetExplorer.Core.Diagnostics;
using UnityAssetExplorer.Core.IO;
using UnityAssetExplorer.Core.IO.Buffers;

namespace UnityAssetExplorer.Core.Assets.AudioClip;

public sealed record AudioDecodedInfo(
    int SampleRate,
    int Channels,
    int BitsPerSample,
    TimeSpan Duration,
    int PeakCount,
    float[] Peaks)
{
    /// <summary>Per-channel sample frames written to the WAV data chunk.</summary>
    public long SampleCount { get; init; }

    /// <summary>Decoded PCM bytes in the WAV data chunk (excludes the 44-byte header).</summary>
    public long DataBytes { get; init; }
}

/// <summary>On-disk waveform peaks format shared with the host (min/max float pairs, little endian).</summary>
public static class WavePeaksFile
{
    /// <summary>"PKF1" as a little-endian int32; a mismatched magic rejects the file.</summary>
    public const int Magic = 0x31464B50;
}

/// <summary>
/// Managed FSB parsing/rebuild (Fmod5Sharp) plus WAV remux. Never initializes an audio device.
/// Codecs exposed by Fmod5Sharp as Ogg/MP3 are decoded through NAudio; unsupported platform codecs
/// fail with a diagnostic instead of writing a mislabeled file.
/// </summary>
public static class AudioClipDecoder
{
    /// <summary>Waveform buckets the host renders; min/max pairs are <c>2 * DefaultPeakCount</c> floats.</summary>
    public const int DefaultPeakCount = 1024;

    /// <summary>Streaming scratch size; the frame walk below keeps any partial frame across blocks.</summary>
    private const int ReadBufferBytes = 1 << 16;

    public static bool TryReadBank(AudioClipView view, CancellationToken cancellationToken,
        out FmodSoundBank bank, out string? error)
    {
        ArgumentNullException.ThrowIfNull(view);
        bank = null!;
        error = null;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            bank = FsbLoader.LoadFsbFromStream(view.OpenDataStream(cancellationToken));
            if (bank.Samples.Count == 0)
            {
                error = "The FSB bank contains no samples.";
                return false;
            }
            return true;
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or ArgumentException or
            NotSupportedException or EndOfStreamException)
        {
            error = ex.Message;
            return false;
        }
    }

    /// <summary>Rebuilds the selected subsound into a standard WAV file without touching a device.</summary>
    public static AudioDecodedInfo WriteWav(AudioClipView view, string path,
        int peakCount = DefaultPeakCount, bool writePeaks = true, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(view);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentOutOfRangeException.ThrowIfNegative(peakCount);
        // A bucket array is a CLR array, so the real limit is Array.MaxLength (checked as long, not
        // an application quota). peakCount * 2 must not overflow int on the way there.
        if (peakCount > Array.MaxLength / 2)
        {
            throw new SystemCapacityException(
                $"Requested {peakCount} peak buckets exceed the CLR array capacity ({Array.MaxLength / 2}).");
        }

        cancellationToken.ThrowIfCancellationRequested();

        using var stream = view.OpenDataStream(cancellationToken);
        var bank = FsbLoader.LoadFsbFromStream(stream);
        if (bank.Samples.Count == 0) throw new InvalidDataException("The FSB bank contains no samples.");

        var index = view.Info.SubsoundIndex;
        if (index < 0 || index >= bank.Samples.Count) index = 0;
        var sample = bank.Samples[index];
        if (TryGetRawPcmPayload(sample, bank.Header.AudioType, out var rawFormat, out var rawData, out var rawLength))
        {
            return WriteRawPcmWav(path, rawFormat, rawData, rawLength, peakCount, writePeaks, cancellationToken);
        }

        if (!TryRebuildExtended(sample, bank.Header.AudioType, out var encoded, out var extension) &&
            !sample.RebuildAsStandardFileFormat(out encoded, out extension))
            throw new NotSupportedException(
                $"FSB sample '{sample.Name}' uses codec {bank.Header.AudioType}; WAV conversion is not supported for it. " +
                "Use the original-payload audio export to preserve the encoded sample data.");

        cancellationToken.ThrowIfCancellationRequested();
        // Fmod5Sharp zeroes the RIFF/data sizes for some codecs (e.g. IMA ADPCM); patch them here so
        // both NAudio and the signature inspector see a self-consistent container.
        NormalizeWaveSizes(encoded);
        using var encodedStream = new MemoryStream(encoded, writable: false);
        // The rebuilt payload's own signature decides the reader; the extension is informational.
        var headerInfo = WaveContainerInspector.Inspect(encodedStream);
        using WaveStream reader = ResolveReader(sample, encodedStream, extension, headerInfo, bank.Header.AudioType);
        var format = reader.WaveFormat;
        if (format.Encoding is not (WaveFormatEncoding.Pcm or WaveFormatEncoding.IeeeFloat))
            throw new NotSupportedException(
                $"FSB sample '{sample.Name}' decoded to unsupported WAV encoding {format.Encoding}.");
        if (format.Channels <= 0 || format.SampleRate <= 0 || format.BitsPerSample <= 0)
            throw new InvalidDataException("FSB sample decoded to an invalid wave format.");

        var frameBytes = FrameStride(format);
        var duration = reader.TotalTime;
        var totalFrames = EstimateTotalFrames(duration, format, reader.Length, frameBytes);
        var peaks = new float[ArrayCapacity.Length(checked((long)peakCount * 2))];
        var framesSeen = 0L;
        var dataLength = 0L;

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16))
            {
                var header = WriteHeader(output, format, 0);
                // NAudio's WaveStream readers reject a read whose count is not a whole number of
                // blocks, so the scratch read is rounded down to the block boundary (never below one).
                var blockAlign = Math.Max(1, format.BlockAlign);
                var readBytes = Math.Max(blockAlign, ReadBufferBytes - ReadBufferBytes % blockAlign);
                var buffer = ArrayPool<byte>.Shared.Rent(readBytes + frameBytes);
                var carry = ArrayPool<byte>.Shared.Rent(frameBytes);
                try
                {
                    var carryLength = 0;
                    int read;
                    while ((read = reader.Read(buffer, 0, readBytes)) > 0)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        output.Write(buffer, 0, read);
                        if (peakCount > 0)
                        {
                            // Prefix the bytes of an unfinished frame from the previous block, so a
                            // read that does not end on a frame boundary can never misalign frames.
                            var previous = carry.AsSpan(0, carryLength);
                            previous.CopyTo(buffer.AsSpan(0, carryLength));
                            buffer.AsSpan(0, read).CopyTo(buffer.AsSpan(carryLength));
                            var combined = buffer.AsSpan(0, carryLength + read);
                            var consumed = AccumulatePeaks(combined, format, frameBytes, ref framesSeen,
                                totalFrames, peaks, peakCount);
                            carryLength = combined.Length - consumed;
                            combined[consumed..].CopyTo(carry);
                        }
                    }
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(buffer);
                    ArrayPool<byte>.Shared.Return(carry);
                }

                dataLength = output.Position - header;
                if ((dataLength & 1) != 0) output.WriteByte(0);
                output.Position = 4;
                WriteUInt32(output, checked((uint)(output.Length - 8)));
                output.Position = header - 4;
                WriteUInt32(output, checked((uint)dataLength));
            }

            File.Move(temporary, path, overwrite: true);
            // Peaks are a GUI-preview cache, not an exported asset. Export callers disable this
            // side file so a WAV export never leaks an undeclared *.peaks into the output.
            if (writePeaks) WritePeaks(Path.ChangeExtension(path, ".peaks"), peaks);
        }
        catch
        {
            // A failed or canceled decode must not leave a truncated WAV behind.
            try { File.Delete(temporary); } catch (Exception) { }
            throw;
        }

        return new(format.SampleRate, format.Channels, format.BitsPerSample, duration, peakCount, peaks)
        {
            // Frame stride is the WAV block size; the padded length is even, so this is exact.
            SampleCount = dataLength / frameBytes,
            DataBytes = dataLength,
        };
    }

    /// <summary>
    /// Reads the format facts from a WAV written by <see cref="WriteWav"/> without decoding the audio.
    /// Used on a cache hit so the preview overlay can still report decoded size and sample count.
    /// Returns null when the file is missing or not a RIFF/WAVE the decoder wrote.
    /// </summary>
    public static AudioDecodedInfo? ReadDecodedInfo(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            return ReadDecodedInfo((Stream)stream);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>Reads the same WAV facts from a VFS extent, without a physical file.</summary>
    public static AudioDecodedInfo? ReadDecodedInfo(IRandomAccessSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        try
        {
            using var stream = new SourceReadStream(source);
            return ReadDecodedInfo((Stream)stream);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException)
        {
            return null;
        }
    }

    private static AudioDecodedInfo? ReadDecodedInfo(Stream stream)
    {
        Span<byte> header = stackalloc byte[12];
        if (stream.ReadAtLeast(header, header.Length, throwOnEndOfStream: false) != header.Length ||
            !header[..4].SequenceEqual("RIFF"u8) || !header[8..12].SequenceEqual("WAVE"u8))
        {
            return null;
        }

        Span<byte> chunk = stackalloc byte[8];
        Span<byte> fmt = stackalloc byte[16];
        var length = stream.Length;
        int channels = 0, sampleRate = 0, bits = 0;
        long dataBytes = 0;
        while (stream.Position + 8 <= length)
        {
            if (stream.ReadAtLeast(chunk, 8, throwOnEndOfStream: false) != 8) return null;
            var size = BinaryPrimitives.ReadUInt32LittleEndian(chunk[4..]);
            var sizeLength = (long)size + ((size & 1) != 0 ? 1 : 0);
            if (chunk[..4].SequenceEqual("fmt "u8))
            {
                // Only the leading 16 bytes are needed; skip the rest of the chunk plus its pad.
                if (size < 16) return null;
                if (stream.ReadAtLeast(fmt, fmt.Length, throwOnEndOfStream: false) != fmt.Length) return null;
                channels = BinaryPrimitives.ReadUInt16LittleEndian(fmt[2..]);
                sampleRate = (int)BinaryPrimitives.ReadUInt32LittleEndian(fmt[4..]);
                bits = BinaryPrimitives.ReadUInt16LittleEndian(fmt[14..]);
                stream.Position = Math.Min(length, stream.Position + sizeLength - 16);
            }
            else if (chunk[..4].SequenceEqual("data"u8))
            {
                dataBytes = Math.Min(size, length - stream.Position);
                break;
            }
            else
            {
                stream.Position = Math.Min(length, stream.Position + sizeLength);
            }
        }

        if (channels <= 0 || sampleRate <= 0 || bits <= 0) return null;
        var blockAlign = Math.Max(1, channels * (bits / 8));
        var frames = dataBytes / blockAlign;
        var duration = TimeSpan.FromSeconds(sampleRate > 0 ? (double)frames / sampleRate : 0);
        return new AudioDecodedInfo(sampleRate, channels, bits, duration, 0, [])
        {
            SampleCount = frames,
            DataBytes = dataBytes,
        };
    }

    /// <summary>Writes the min/max peak pairs used by the host waveform (thousands of floats, atomic replace).</summary>
    public static void WritePeaks(string path, ReadOnlySpan<float> peaks)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                var header = new byte[8];
                BinaryPrimitives.WriteInt32LittleEndian(header, WavePeaksFile.Magic);
                BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(4), peaks.Length);
                stream.Write(header);
                var bytes = ArrayPool<byte>.Shared.Rent(peaks.Length * sizeof(float));
                try
                {
                    for (var i = 0; i < peaks.Length; i++)
                        BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(i * sizeof(float)), peaks[i]);
                    stream.Write(bytes, 0, peaks.Length * sizeof(float));
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(bytes);
                }
            }

            File.Move(temporary, path, overwrite: true);
        }
        catch
        {
            try { File.Delete(temporary); } catch (Exception) { }
            throw;
        }
    }

    /// <summary>Reads a peaks file written by <see cref="WritePeaks"/>; false when missing or invalid.</summary>
    public static bool TryReadPeaks(string path, out float[] peaks, CancellationToken cancellationToken = default)
    {
        peaks = [];
        if (!File.Exists(path)) return false;
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            return TryReadPeaks((Stream)stream, out peaks, cancellationToken);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }

    /// <summary>Reads the peak block from a VFS extent, without a physical file.</summary>
    public static bool TryReadPeaks(IRandomAccessSource source, out float[] peaks,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        try
        {
            using var stream = new SourceReadStream(source);
            return TryReadPeaks((Stream)stream, out peaks, cancellationToken);
        }
        catch (Exception ex) when (ex is IOException or ArgumentException)
        {
            peaks = [];
            return false;
        }
    }

    private static bool TryReadPeaks(Stream stream, out float[] peaks, CancellationToken cancellationToken)
    {
        peaks = [];
        Span<byte> header = stackalloc byte[8];
        if (stream.ReadAtLeast(header, header.Length, throwOnEndOfStream: false) != header.Length) return false;
        if (BinaryPrimitives.ReadInt32LittleEndian(header) != WavePeaksFile.Magic) return false;
        var count = BinaryPrimitives.ReadInt32LittleEndian(header[4..]);
        if (count < 0 || count > (stream.Length - 8) / sizeof(float)) return false;
        cancellationToken.ThrowIfCancellationRequested();
        var values = new float[ArrayCapacity.Length(count)];
        var bytes = ArrayPool<byte>.Shared.Rent(count * sizeof(float));
        try
        {
            stream.ReadExactly(bytes, 0, count * sizeof(float));
            for (var i = 0; i < count; i++)
                values[i] = BinaryPrimitives.ReadSingleLittleEndian(bytes.AsSpan(i * sizeof(float)));
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(bytes);
        }

        peaks = values;
        return true;
    }

    /// <summary>
    /// Resolves raw PCM24/PCMFLOAT straight from the FSB sample. These are written directly to
    /// WAV without first materializing a second WAV and decoding it again through NAudio.
    /// </summary>
    private static bool TryGetRawPcmPayload(FmodSample sample, FmodAudioType codec,
        out WaveFormat format, out byte[] data, out int length)
    {
        format = null!;
        data = [];
        length = 0;
        if (codec is not (FmodAudioType.PCM24 or FmodAudioType.PCMFLOAT))
        {
            return false;
        }

        var channels = (int)sample.Metadata.Channels;
        var frequency = (int)sample.Metadata.Frequency;
        if (channels <= 0 || frequency <= 0)
            throw new InvalidDataException($"FSB sample '{sample.Name}' has invalid channel/sample-rate metadata.");
        var bytesPerSample = codec == FmodAudioType.PCM24 ? 3 : 4;
        var expected = checked((long)sample.Metadata.SampleCount * channels * bytesPerSample);
        if (expected > Array.MaxLength)
            throw new SystemCapacityException(
                $"FSB sample '{sample.Name}' PCM payload is {expected} bytes; the CLR array limit is {Array.MaxLength}.");
        if (expected > sample.SampleBytes.Length)
            throw new InvalidDataException(
                $"FSB sample '{sample.Name}' declares {sample.Metadata.SampleCount} frames but carries only " +
                $"{sample.SampleBytes.Length} bytes of PCM data.");

        format = WaveContainerInspector.BuildRawPcmFormat(sample, codec);
        data = sample.SampleBytes;
        length = (int)expected;
        return true;
    }

    /// <summary>
    /// Writes a raw PCM WAV in one pass. The caller already validated peakCount and the sample
    /// layout; this path intentionally avoids an intermediate WAV and a second decode pass.
    /// </summary>
    private static AudioDecodedInfo WriteRawPcmWav(string path, WaveFormat format, byte[] source,
        int length, int peakCount, bool writePeaks, CancellationToken cancellationToken)
    {
        var frameBytes = FrameStride(format);
        var totalFrames = frameBytes > 0 ? length / frameBytes : 0L;
        var peaks = new float[ArrayCapacity.Length(checked((long)peakCount * 2))];
        if (peakCount > 0 && length > 0)
        {
            var framesSeen = 0L;
            AccumulatePeaks(source.AsSpan(0, length), format, frameBytes, ref framesSeen,
                Math.Max(1L, totalFrames), peaks, peakCount);
        }

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16))
            {
                var header = WriteHeader(output, format, 0);
                output.Write(source, 0, length);
                if ((length & 1) != 0) output.WriteByte(0);
                output.Position = 4;
                WriteUInt32(output, checked((uint)(output.Length - 8)));
                output.Position = header - 4;
                WriteUInt32(output, checked((uint)length));
            }

            File.Move(temporary, path, overwrite: true);
            if (writePeaks) WritePeaks(Path.ChangeExtension(path, ".peaks"), peaks);
        }
        catch
        {
            try { File.Delete(temporary); } catch (Exception) { }
            throw;
        }

        return new(format.SampleRate, format.Channels, format.BitsPerSample,
            TimeSpan.FromSeconds(format.SampleRate > 0 ? (double)totalFrames / format.SampleRate : 0),
            peakCount, peaks)
        {
            SampleCount = totalFrames,
            DataBytes = length,
        };
    }

    /// <summary>
    /// Codec that Fmod5Sharp can expose but does not rebuild to a standard container: FSB's native
    /// MPEG frame stream. The MPEG bytes are the MP3 payload stored verbatim by FMOD (no FSB
    /// wrapper); NAudio validates the frame header and decodes it.
    /// </summary>
    private static bool TryRebuildExtended(FmodSample sample, FmodAudioType codec,
        out byte[] data, out string extension)
    {
        if (codec != FmodAudioType.MPEG)
        {
            data = [];
            extension = string.Empty;
            return false;
        }

        data = sample.SampleBytes;
        extension = "mp3";
        if (data.Length == 0) return false;
        using var probe = new MemoryStream(data, writable: false);
        return WaveContainerInspector.Inspect(probe).Kind == WaveContainerKind.Mp3;
    }

    /// <summary>
    /// Picks a NAudio reader for the rebuilt payload. A recognized WAVE header is read as-is; Ogg and
    /// MP3 use their codec readers; anything else is treated as raw PCM with a synthesized format.
    /// </summary>
    private static WaveStream ResolveReader(FmodSample sample, Stream encoded, string extension,
        WaveContainerInfo info, FmodAudioType codec)
    {
        // The rebuilt FYI extension is not a contract; the payload signature and the FSB codec are.
        switch (info.Kind)
        {
            case WaveContainerKind.Wave:
                encoded.Position = 0;
                return new WaveFileReader(encoded);
            case WaveContainerKind.Ogg when extension.Equals("ogg", StringComparison.OrdinalIgnoreCase):
                encoded.Position = 0;
                return new VorbisWaveReader(encoded);
            case WaveContainerKind.Mp3 when extension.Equals("mp3", StringComparison.OrdinalIgnoreCase):
                encoded.Position = 0;
                return new Mp3FileReader(encoded);
            default:
                // Raw PCM (or a container NAudio cannot read): declare the layout from FSB metadata.
                return new PcmStreamReader(encoded, WaveContainerInspector.BuildRawPcmFormat(sample, codec), 0);
        }
    }

    /// <summary>
    /// Fmod5Sharp leaves the RIFF and data size fields as zero for some codecs (notably IMA ADPCM),
    /// because it expects the caller to patch them. NAudio bounds its chunk scan by the RIFF size, so
    /// a zero size hides the fmt chunk and fails with "No fmt chunk found". Rewrites both sizes from
    /// the actual chunk layout when they are zero; other values are left untouched.
    /// </summary>
    private static void NormalizeWaveSizes(byte[] payload)
    {
        if (payload.Length < 44) return;
        // Only little-endian RIFF is patched; a big-endian RIFX would need byte-swapped writes and
        // is not produced by Fmod5Sharp, so it is left for the reader to reject with a clear error.
        if (!payload.AsSpan(0, 4).SequenceEqual("RIFF"u8)) return;
        if (!payload.AsSpan(8, 4).SequenceEqual("WAVE"u8)) return;

        var position = 12;
        var dataPosition = -1;
        while (position + 8 <= payload.Length)
        {
            var size = BinaryPrimitives.ReadUInt32LittleEndian(payload.AsSpan(position + 4));
            if (payload.AsSpan(position, 4).SequenceEqual("data"u8))
            {
                dataPosition = position;
                break;
            }

            var skip = (long)size + (size & 1);
            if (skip > int.MaxValue || position + 8L + skip > payload.Length) return;
            position += 8 + (int)skip;
        }

        if (dataPosition < 0) return;

        var dataSize = checked((uint)(payload.Length - dataPosition - 8));
        if (BinaryPrimitives.ReadUInt32LittleEndian(payload.AsSpan(dataPosition + 4)) == 0)
            BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(dataPosition + 4), dataSize);
        if (BinaryPrimitives.ReadUInt32LittleEndian(payload.AsSpan(4)) == 0)
            BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(4), checked((uint)(payload.Length - 8)));
    }

    /// <summary>
    /// Byte count per frame. Never zero: a codec that reports neither BlockAlign nor channels still
    /// walks one byte per frame instead of dividing by zero.
    /// </summary>
    private static int FrameStride(WaveFormat format)
    {
        if (format.BlockAlign > 0) return format.BlockAlign;
        var sampleBytes = Math.Max(1, format.BitsPerSample / 8);
        return format.Channels > 0 ? format.Channels * sampleBytes : sampleBytes;
    }

    /// <summary>
    /// Frame count used only to bucket peaks, clamped to at least one so a zero-duration stream
    /// still walks frames without producing a negative bucket index.
    /// </summary>
    private static long EstimateTotalFrames(TimeSpan duration, WaveFormat format, long streamLength, int frameBytes)
    {
        if (duration > TimeSpan.Zero)
        {
            var fromDuration = (long)Math.Round(duration.TotalSeconds * format.SampleRate);
            if (fromDuration > 0) return fromDuration;
        }

        return streamLength > 0 ? Math.Max(1, streamLength / frameBytes) : 1;
    }

    private static long WriteHeader(Stream output, WaveFormat format, uint dataLength)
    {
        using var writer = new BinaryWriter(output, System.Text.Encoding.UTF8, leaveOpen: true);
        writer.Write("RIFF"u8);
        writer.Write(dataLength == 0 ? 0u : checked((uint)(dataLength + 36)));
        writer.Write("WAVE"u8);
        writer.Write("fmt "u8);
        writer.Write(16u);
        writer.Write((ushort)(format.Encoding == WaveFormatEncoding.IeeeFloat ? 3 : 1));
        writer.Write((ushort)format.Channels);
        writer.Write((uint)format.SampleRate);
        writer.Write((uint)format.AverageBytesPerSecond);
        writer.Write((ushort)format.BlockAlign);
        writer.Write((ushort)format.BitsPerSample);
        writer.Write("data"u8);
        writer.Write(dataLength);
        return output.Position;
    }

    private static void WriteUInt32(Stream output, uint value)
    {
        Span<byte> bytes = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, value);
        output.Write(bytes);
    }

    /// <summary>
    /// Consumes whole frames from <paramref name="data"/> and returns how many bytes were consumed;
    /// the remainder is an incomplete frame the caller must carry into the next block.
    /// </summary>
    private static int AccumulatePeaks(ReadOnlySpan<byte> data, WaveFormat format, int frameBytes,
        ref long framesSeen, long totalFrames, float[] peaks, int peakCount)
    {
        var sampleBytes = Math.Max(1, format.BitsPerSample / 8);
        var consumed = 0;
        for (; consumed + frameBytes <= data.Length; consumed += frameBytes)
        {
            var frame = framesSeen++;
            // Clamped on both ends: frame * peakCount can exceed int.MaxValue for a long stream whose
            // reported duration kept totalFrames small, and a negative bucket would index out of range.
            var bucket = (int)Math.Clamp(frame * (long)peakCount / Math.Max(1L, totalFrames), 0, peakCount - 1);
            var value = 0f;
            var frameData = data.Slice(consumed, frameBytes);
            for (var channel = 0; channel < format.Channels; channel++)
            {
                var at = channel * sampleBytes;
                // A codec that reports more channels than BlockAlign holds stops at the frame edge.
                if (at >= frameData.Length) break;
                var available = Math.Min(sampleBytes, frameData.Length - at);
                var sample = Sample(frameData.Slice(at, available), format.Encoding, available);
                value = Math.Max(value, Math.Abs(sample));
            }

            var minIndex = bucket * 2;
            peaks[minIndex] = Math.Min(peaks[minIndex], -value);
            peaks[minIndex + 1] = Math.Max(peaks[minIndex + 1], value);
        }

        return consumed;
    }

    private static float Sample(ReadOnlySpan<byte> data, WaveFormatEncoding encoding, int bytes)
    {
        if (encoding == WaveFormatEncoding.IeeeFloat && bytes == 4)
            return Math.Clamp(BinaryPrimitives.ReadSingleLittleEndian(data), -1, 1);
        return bytes switch
        {
            1 => (data[0] - 128) / 128f,
            2 => BinaryPrimitives.ReadInt16LittleEndian(data) / 32768f,
            3 => ((data[0] | (data[1] << 8) | ((sbyte)data[2] << 16)) / 8388608f),
            4 => BinaryPrimitives.ReadInt32LittleEndian(data) / 2147483648f,
            _ => 0f,
        };
    }
}
