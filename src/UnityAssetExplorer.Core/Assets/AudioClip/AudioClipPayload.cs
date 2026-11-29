namespace UnityAssetExplorer.Core.Assets.AudioClip;

/// <summary>Container detected from an AudioClip payload's own bytes, not from m_CompressionFormat.</summary>
public enum AudioClipPayloadKind
{
    Unknown,
    Fsb,
    IsoBmff,
    Wave,
    Ogg,
    Mp3,
    Aac,
}

/// <summary>
/// Payload container facts used for the export extension and the preview path. Unity normally
/// stores encoded audio in FSB4/FSB5, but WebGL builds keep AAC in an ISOBMFF (MP4) file; the
/// extension must describe the real container, never the codec inside it.
/// </summary>
public readonly record struct AudioClipPayload(AudioClipPayloadKind Kind, string Extension)
{
    /// <summary>Detects the container from the payload prefix (12 bytes are enough).</summary>
    public static AudioClipPayload Detect(ReadOnlySpan<byte> header)
    {
        if (header.Length >= 4)
        {
            if (header[..4].SequenceEqual("FSB5"u8) || header[..4].SequenceEqual("FSB4"u8))
            {
                return new(AudioClipPayloadKind.Fsb, ".fsb");
            }

            if (header[..4].SequenceEqual("OggS"u8))
            {
                return new(AudioClipPayloadKind.Ogg, ".ogg");
            }

            if (header.Length >= 12 && header[..4].SequenceEqual("RIFF"u8) &&
                header[8..12].SequenceEqual("WAVE"u8))
            {
                return new(AudioClipPayloadKind.Wave, ".wav");
            }
        }

        // ISOBMFF: a 4-byte box size followed by the "ftyp" box type.
        if (header.Length >= 12 && header[4..8].SequenceEqual("ftyp"u8))
        {
            return new(AudioClipPayloadKind.IsoBmff, ".mp4");
        }

        if (header.Length >= 3 && header[..3].SequenceEqual("ID3"u8))
        {
            return new(AudioClipPayloadKind.Mp3, ".mp3");
        }

        if (header.Length >= 2 && header[0] == 0xFF)
        {
            // ADTS AAC uses the 0xFFF syncword with layer bits 00; MPEG audio shares the 11-bit sync.
            if ((header[1] & 0xF6) == 0xF0)
            {
                return new(AudioClipPayloadKind.Aac, ".aac");
            }

            if ((header[1] & 0xE0) == 0xE0)
            {
                return new(AudioClipPayloadKind.Mp3, ".mp3");
            }
        }

        return new(AudioClipPayloadKind.Unknown, ".bin");
    }

    public bool IsFsb => Kind == AudioClipPayloadKind.Fsb;

    /// <summary>Container name for metadata and diagnostics.</summary>
    public string Description => Kind switch
    {
        AudioClipPayloadKind.Fsb => "FSB4/FSB5",
        AudioClipPayloadKind.IsoBmff => "ISOBMFF (MP4)",
        AudioClipPayloadKind.Wave => "RIFF/WAVE",
        AudioClipPayloadKind.Ogg => "Ogg",
        AudioClipPayloadKind.Mp3 => "MPEG audio",
        AudioClipPayloadKind.Aac => "ADTS AAC",
        _ => "unknown container",
    };
}
