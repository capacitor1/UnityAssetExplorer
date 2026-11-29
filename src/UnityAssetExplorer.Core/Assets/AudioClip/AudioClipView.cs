using System.Buffers.Binary;
using System.Buffers;
using System.Globalization;
using UnityAssetExplorer.Core.Formats.SerializedFile;
using UnityAssetExplorer.Core.IO;
using UnityAssetExplorer.Core.IO.Buffers;
using UnityAssetExplorer.Core.Plugins;
using UnityAssetExplorer.Core.Session;

namespace UnityAssetExplorer.Core.Assets.AudioClip;

public sealed record AudioClipInfo(
    string Name,
    int Channels,
    int Frequency,
    int BitsPerSample,
    float Length,
    int CompressionFormat,
    string? SourcePath,
    long Size,
    int SubsoundIndex = 0)
{
    public string CompressionName => CompressionFormat switch
    {
        0 => "PCM",
        1 => "Vorbis",
        2 => "ADPCM",
        3 => "MP3",
        4 => "PSMVAG",
        5 => "HEVAG",
        6 => "XMA",
        7 => "AAC",
        8 => "GCADPCM",
        9 => "ATRAC9",
        _ => CompressionFormat.ToString(CultureInfo.InvariantCulture),
    };
}

/// <summary>
/// AudioClip body plus a lazy handle to its raw payload. Unity normally stores encoded audio in an
/// FSB container (FSB4/FSB5), but WebGL builds keep AAC inside an ISOBMFF (MP4) file; the payload
/// bytes are exported unchanged and are never decoded to WAV unless requested.
/// </summary>
public sealed class AudioClipView
{
    private readonly IRandomAccessSource _dataSource;
    private readonly long _dataOffset;

    private AudioClipView(AudioClipInfo info, IRandomAccessSource dataSource, long dataOffset)
    {
        Info = info;
        _dataSource = dataSource;
        _dataOffset = dataOffset;
    }

    public AudioClipInfo Info { get; }

    public static AudioClipView Read(AssetEntry entry)
        => AssetReadDispatcher.Read(entry, () => ReadStandard(entry));

    public static AudioClipView ReadStandard(AssetEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        if (entry.ClassId != (int)ClassId.AudioClip)
        {
            throw new InvalidDataException($"Object {entry.PathId} is not an AudioClip.");
        }

        var objectSource = entry.Open();
        var order = entry.File.Index.Header.Endianess == 0 ? ByteOrder.LittleEndian : ByteOrder.BigEndian;
        var cursor = new SourceCursor(objectSource, 0, objectSource.Length, order);
        var (major, minor) = ParseVersion(entry.File.UnityVersion);
        var version = entry.File.Index.Header.Version;

        if (entry.File.TargetPlatform == -2)
        {
            cursor.Skip(4); // m_ObjectHideFlags
            var pptrSize = 4 + (version < 14 ? 4 : 8);
            cursor.Skip(pptrSize * 2L);
        }

        var name = cursor.ReadAlignedString();

        int channels;
        int frequency;
        int bitsPerSample;
        float length;
        int compressionFormat;
        int subsoundIndex = 0;
        string? sourcePath = null;
        long offset = 0;
        long size;

        if (major < 5)
        {
            cursor.Skip(4); // m_Format
            cursor.Skip(4); // m_Type
            cursor.Skip(1); // m_3D
            cursor.Skip(1); // m_UseHardware
            cursor.Align(4);

            channels = 1;
            frequency = 0;
            bitsPerSample = 0;
            length = 0;
            compressionFormat = 0;

            if (major >= 4 || (major == 3 && minor >= 2))
            {
                cursor.Skip(4); // m_Stream
                size = cursor.ReadInt32();
                var aligned = size % 4 != 0 ? size + 4 - size % 4 : size;
                if (cursor.Remaining != aligned)
                {
                    offset = cursor.ReadUInt32();
                    sourcePath = entry.File.Index.Externals.Count > 0
                        ? entry.File.DisplayPath + ".resS"
                        : null;
                }
            }
            else
            {
                size = cursor.ReadInt32();
            }
        }
        else
        {
            cursor.Skip(4); // m_LoadType
            channels = cursor.ReadInt32();
            frequency = cursor.ReadInt32();
            bitsPerSample = cursor.ReadInt32();
            length = cursor.ReadSingle();
            cursor.Skip(1); // m_IsTrackerFormat
            cursor.Align(4);
            subsoundIndex = cursor.ReadInt32();
            cursor.Skip(1); // m_PreloadAudioData
            cursor.Skip(1); // m_LoadInBackground
            cursor.Skip(1); // m_Legacy3D
            cursor.Align(4);

            sourcePath = cursor.ReadAlignedString();
            offset = cursor.ReadInt64();
            size = cursor.ReadInt64();
            compressionFormat = cursor.ReadInt32();
        }

        if (size < 0 || offset < 0)
        {
            throw new InvalidDataException($"AudioClip '{name}' declares size {size}.");
        }

        var info = new AudioClipInfo(
            name,
            channels,
            frequency,
            bitsPerSample,
            length,
            compressionFormat,
            string.IsNullOrEmpty(sourcePath) ? null : sourcePath,
            size,
            subsoundIndex);

        if (!string.IsNullOrEmpty(sourcePath))
        {
            var external = entry.File.ResolveExternal(sourcePath);
            if (external is null)
            {
                throw new FileNotFoundException($"Audio resource '{sourcePath}' was not found.", sourcePath);
            }

            if (offset < 0 || offset > external.Length || size > external.Length - offset)
            {
                throw new InvalidDataException(
                    $"AudioClip '{name}' range 0x{offset:X}+0x{size:X} is outside '{sourcePath}'.");
            }

            return new AudioClipView(info, external, offset);
        }

        if (size > objectSource.Length - cursor.Position)
        {
            throw new InvalidDataException(
                $"AudioClip '{name}' inline size {size} exceeds object size {objectSource.Length}.");
        }

        return new AudioClipView(info, objectSource, cursor.Position);
    }

    /// <summary>
    /// Container facts read from the payload's own bytes (at most the first 12 bytes). The export
    /// extension and the preview path follow this value, not <see cref="AudioClipInfo.CompressionFormat"/>.
    /// </summary>
    public AudioClipPayload Payload
    {
        get
        {
            Span<byte> header = stackalloc byte[12];
            var length = (int)Math.Min(header.Length, Info.Size);
            if (length <= 0)
            {
                return new AudioClipPayload(AudioClipPayloadKind.Unknown, ".bin");
            }

            _dataSource.ReadExactly(_dataOffset, header[..length]);
            return AudioClipPayload.Detect(header[..length]);
        }
    }

    /// <summary>Seekable view over exactly the encoded payload; the caller does not own the source.</summary>
    public IRandomAccessSource DataSlice => new SourceSlice(_dataSource, _dataOffset, Info.Size);

    /// <summary>A non-owning seekable stream over the encoded payload for managed codecs.</summary>
    public Stream OpenDataStream(CancellationToken cancellationToken = default)
        => new SourceReadStream(DataSlice, cancellationToken);

    public void CopyTo(Stream destination, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(destination);

        var buffer = ArrayPool<byte>.Shared.Rent(1 << 16);
        try
        {
            var copied = 0L;
            while (copied < Info.Size)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var count = (int)Math.Min(buffer.Length, Info.Size - copied);
                _dataSource.ReadExactly(_dataOffset + copied, buffer.AsSpan(0, count));
                destination.Write(buffer, 0, count);
                copied += count;
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    /// <summary>Explicit materialization; larger streaming payloads are not limited by this array API.</summary>
    public byte[] ReadAllBytes()
    {
        var result = new byte[ArrayCapacity.Length(Info.Size)];
        _dataSource.ReadExactly(_dataOffset, result);
        return result;
    }

    public long Export(string path, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        cancellationToken.ThrowIfCancellationRequested();

        var directory = Path.GetDirectoryName(Path.GetFullPath(path));
        if (directory is not null)
        {
            Directory.CreateDirectory(directory);
        }

        using var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16);
        CopyTo(stream, cancellationToken);
        stream.Flush();
        return stream.Length;
    }

    private static (int Major, int Minor) ParseVersion(string unityVersion)
    {
        var parts = unityVersion.Split('.', 4);
        var major = parts.Length > 0 && int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var m)
            ? m
            : 5;
        var minor = parts.Length > 1 && int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var n)
            ? n
            : 0;
        return (major, minor);
    }
}
