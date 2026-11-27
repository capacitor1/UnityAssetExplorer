using Fmod5Sharp.FmodTypes;
using NAudio.Wave;

namespace UnityAssetExplorer.Core.Assets.AudioClip;

internal enum WaveContainerKind
{
    /// <summary>Raw PCM with no container header (FSB PCM / IMA-ADPCM / GCADPCM rebuilds).</summary>
    RawPcm,
    /// <summary>A RIFF/RIFX WAVE container that carries its own fmt/data chunks.</summary>
    Wave,
    Ogg,
    Mp3,
}

/// <summary>What the rebuilt FSB payload actually is, decided from its own signature.</summary>
internal readonly record struct WaveContainerInfo(WaveContainerKind Kind);

/// <summary>
/// Detects the container that Fmod5Sharp rebuilt by parsing the payload signature. This is a format
/// container check, not content sniffing for asset discovery: a RIFF/RIFX WAVE is read as-is,
/// Ogg/MP3 use their codec readers, and everything else is raw PCM described by the FSB metadata.
/// </summary>
internal static class WaveContainerInspector
{
    public static WaveContainerInfo Inspect(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        var start = stream.Position;
        Span<byte> head = stackalloc byte[12];
        var read = ReadFully(stream, head);
        stream.Position = start;

        if (read >= 12 && (head[..4].SequenceEqual("RIFF"u8) || head[..4].SequenceEqual("RIFX"u8)) &&
            head[8..12].SequenceEqual("WAVE"u8))
        {
            return new(WaveContainerKind.Wave);
        }

        if (read >= 4 && head[..4].SequenceEqual("OggS"u8)) return new(WaveContainerKind.Ogg);
        if (read >= 3 && head[..3].SequenceEqual("ID3"u8)) return new(WaveContainerKind.Mp3);
        if (read >= 2 && head[0] == 0xFF && (head[1] & 0xE0) == 0xE0) return new(WaveContainerKind.Mp3);
        return new(WaveContainerKind.RawPcm);
    }

    private static int ReadFully(Stream stream, Span<byte> destination)
    {
        var total = 0;
        while (total < destination.Length)
        {
            var read = stream.Read(destination[total..]);
            if (read <= 0) break;
            total += read;
        }

        return total;
    }

    /// <summary>
    /// PCM layout for a raw FSB sample: sample rate and channel count come from the FSB metadata,
    /// the bit depth from the codec. A rebuilt PCM payload is 16-bit; the other raw rebuilds
    /// (ADPCM variants) are expanded to 16-bit PCM by Fmod5Sharp as well.
    /// </summary>
    public static WaveFormat BuildRawPcmFormat(FmodSample sample, FmodAudioType codec)
    {
        var sampleRate = (int)sample.Metadata.Frequency;
        var channels = (int)sample.Metadata.Channels;
        if (sampleRate <= 0) sampleRate = 44100;
        if (channels <= 0) channels = 2;
        var bits = codec switch
        {
            FmodAudioType.PCM8 => 8,
            FmodAudioType.PCM16 => 16,
            FmodAudioType.PCM24 => 24,
            FmodAudioType.PCM32 => 32,
            FmodAudioType.PCMFLOAT => 32,
            _ => 16,
        };
        return bits switch
        {
            8 => new WaveFormat(sampleRate, 8, channels),
            24 => new WaveFormat(sampleRate, 24, channels),
            32 when codec == FmodAudioType.PCMFLOAT => WaveFormat.CreateIeeeFloatWaveFormat(sampleRate, channels),
            32 => new WaveFormat(sampleRate, 32, channels),
            _ => new WaveFormat(sampleRate, 16, channels),
        };
    }
}

/// <summary>
/// Streams a raw PCM payload as a <see cref="WaveStream"/> so playback and peaks always see a valid
/// <see cref="WaveFormat"/> instead of failing with "No fmt chunk found".
/// </summary>
internal sealed class PcmStreamReader : WaveStream
{
    private readonly Stream _source;
    private readonly long _start;
    private readonly long _length;

    public PcmStreamReader(Stream source, WaveFormat format, long start)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(format);
        WaveFormat = format;
        _source = source;
        _start = Math.Clamp(start, 0, source.Length);
        _length = source.Length - _start;
        source.Position = _start;
    }

    public override WaveFormat WaveFormat { get; }

    public override long Length => _length;

    public override long Position
    {
        get => _source.Position - _start;
        set => _source.Position = _start + Math.Clamp(value, 0, _length);
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        var remaining = _length - Position;
        if (remaining <= 0) return 0;
        return _source.Read(buffer, offset, (int)Math.Min(count, remaining));
    }
}
