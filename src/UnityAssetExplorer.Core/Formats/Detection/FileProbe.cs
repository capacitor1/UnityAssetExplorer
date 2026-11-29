using System.Buffers.Binary;
using UnityAssetExplorer.Core.IO;

namespace UnityAssetExplorer.Core.Formats.Detection;

/// <summary>
/// Cheap signature and header probing. This only classifies a source; it never trusts a
/// classification enough to skip validation in the real parser.
/// </summary>
public static class FileProbe
{
    private static ReadOnlySpan<byte> UnityFsMagic => "UnityFS\0"u8;
    private static ReadOnlySpan<byte> UnityWebMagic => "UnityWeb"u8;
    private static ReadOnlySpan<byte> UnityWebDataMagic => "UnityWebData1.0"u8;
    private static ReadOnlySpan<byte> UnityRawMagic => "UnityRaw"u8;

    public static FileKind Detect(IRandomAccessSource source)
    {
        ArgumentNullException.ThrowIfNull(source);

        Span<byte> header = stackalloc byte[64];
        var length = (int)Math.Min(source.Length, header.Length);
        if (length == 0)
        {
            return FileKind.Unknown;
        }

        var read = header[..length];
        source.ReadExactly(0, read);
        return Detect(read, source.Length);
    }

    public static FileKind Detect(ReadOnlySpan<byte> header, long sourceLength)
    {
        if (header.StartsWith(UnityFsMagic))
        {
            return FileKind.UnityFsBundle;
        }

        // "UnityWebData1.0" also starts with the legacy "UnityWeb" bundle magic, so probe it first.
        if (header.StartsWith(UnityWebDataMagic))
        {
            return FileKind.UnityWebData;
        }

        if (header.StartsWith(UnityWebMagic) || header.StartsWith(UnityRawMagic))
        {
            return FileKind.UnityWebBundle;
        }

        if (header.Length >= 2 && header[0] == 0x1F && header[1] == 0x8B)
        {
            return FileKind.Gzip;
        }

        if (header.Length >= 4 && header[0] == (byte)'P' && header[1] == (byte)'K' &&
            header[2] is 3 or 5 or 7 && header[3] is 4 or 6 or 8)
        {
            return FileKind.Zip;
        }

        if (LooksLikeSerializedFile(header, sourceLength))
        {
            return FileKind.SerializedFile;
        }

        return LooksLikeText(header) ? FileKind.Text : FileKind.Unknown;
    }

    private static bool LooksLikeSerializedFile(ReadOnlySpan<byte> header, long sourceLength)
    {
        // The probe deliberately validates only the signature/version shape. A stale fileSize, zero
        // metadataSize, or a writer-specific dataOffset must still be classified here so the real
        // parser can report the actual format error instead of the probe hiding the file. A metadata
        // size larger than the source cannot be valid, and rejecting it keeps container signatures
        // whose size bytes happen to look like a version from being classified as SerializedFile.
        if (header.Length < 20)
        {
            return false;
        }

        var metadataSize = BinaryPrimitives.ReadUInt32BigEndian(header);
        if (metadataSize > sourceLength)
        {
            return false;
        }

        var version = BinaryPrimitives.ReadUInt32BigEndian(header[8..]);
        if (version is < 9 or > 30)
        {
            return false;
        }

        return version < 22 || header.Length >= 48;
    }

    private static bool LooksLikeText(ReadOnlySpan<byte> header)
    {
        if (header.IndexOf((byte)0) >= 0)
        {
            return false;
        }

        foreach (var value in header)
        {
            if (value is < 0x09 or > 0x7E && value is not (0x0A or 0x0D))
            {
                return false;
            }
        }

        return true;
    }
}
