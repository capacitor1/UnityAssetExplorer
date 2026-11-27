// Standard field order: AnimeStudio/AssetStudio (MIT). See THIRD-PARTY-NOTICES.md.
using UnityAssetExplorer.Core.Assets.Common;
using UnityAssetExplorer.Core.Formats.SerializedFile;
using UnityAssetExplorer.Core.IO;
using UnityAssetExplorer.Core.IO.Buffers;
using UnityAssetExplorer.Core.Plugins;
using UnityAssetExplorer.Core.Session;

namespace UnityAssetExplorer.Core.Assets.VideoClip;

/// <summary>
/// A Unity <c>VideoClip</c> (class 329). The encoded video is either embedded after the object
/// body or stored in an external <c>.resource</c> file; either way it is exposed as a source slice
/// and streamed on export, never copied into a managed array.
/// </summary>
public sealed class VideoClipView
{
    private VideoClipView(
        IRandomAccessSource? dataSource,
        long dataOffset,
        long dataLength,
        string name,
        string originalPath,
        string? missingExternalSource)
    {
        DataSource = dataSource;
        DataOffset = dataOffset;
        DataLength = dataLength;
        Name = name;
        OriginalPath = originalPath;
        MissingExternalSource = missingExternalSource;
    }

    public string Name { get; }

    /// <summary>The import path stored in the asset, e.g. <c>Assets/Video/.../clip.mp4</c>.</summary>
    public string OriginalPath { get; }

    /// <summary>Resolved external resource, or the object slice for inline video data.</summary>
    public IRandomAccessSource? DataSource { get; }

    public long DataOffset { get; }

    public long DataLength { get; }

    /// <summary>Set when the clip references an external file that could not be resolved.</summary>
    public string? MissingExternalSource { get; }

    public bool HasData => DataLength > 0 && DataSource is not null;

    public string Extension
    {
        get
        {
            // Import paths may use either separator, independent of the host operating system.
            var leaf = OriginalPath.AsSpan();
            var separator = leaf.LastIndexOfAny('/', '\\');
            leaf = leaf[(separator + 1)..];
            var extension = Path.GetExtension(leaf).ToString();
            if (string.IsNullOrEmpty(extension) || extension == ".")
            {
                return ".bytes";
            }

            foreach (var character in extension)
            {
                if (character != '.' && !char.IsAsciiLetterOrDigit(character))
                {
                    return ".bytes";
                }
            }

            return extension.ToLowerInvariant();
        }
    }

    public static VideoClipView Read(
        AssetEntry entry, CancellationToken cancellationToken = default)
        => AssetReadDispatcher.Read(entry, () => ReadStandard(entry, cancellationToken), cancellationToken);

    public static VideoClipView ReadStandard(
        AssetEntry entry, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (entry.ClassId != (int)ClassId.VideoClip)
        {
            throw new InvalidDataException($"Object {entry.PathId} is not a VideoClip.");
        }

        var order = entry.File.Index.Header.Endianess != 0 ? ByteOrder.BigEndian : ByteOrder.LittleEndian;
        return ReadObject(
            entry.Open(),
            UnityVersion.Parse(entry.File.UnityVersion),
            entry.File.Index.Header.Version,
            order,
            entry.File.ResolveExternal,
            entry.File.TargetPlatform,
            cancellationToken);
    }

    /// <summary>Test seam: parses an object payload without a full SerializedFile.</summary>
    internal static VideoClipView ReadObject(
        IRandomAccessSource source,
        UnityVersion version,
        uint fileVersion,
        ByteOrder order,
        Func<string, IRandomAccessSource?>? externalResolver,
        int targetPlatform = 19,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        cancellationToken.ThrowIfCancellationRequested();
        // Metadata is small; do not prefetch an inline video's first block into a metadata buffer.
        var cursor = new SourceCursor(source, 0, source.Length, order, cancellationToken: cancellationToken);
        SerializedObjectHeader.SkipEditorExtension(cursor, fileVersion, targetPlatform);

        var name = cursor.ReadAlignedString();
        var originalPath = cursor.ReadAlignedString();

        cursor.Skip(16); // m_ProxyWidth / m_ProxyHeight / m_Width / m_Height
        if (version.AtLeast(2017, 2))
        {
            cursor.Skip(8); // m_PixelAspectRatioNum / m_PixelAspectRatioDen
        }

        cursor.Skip(8); // m_FrameRate (double)
        cursor.Skip(8); // m_FrameCount
        cursor.Skip(4); // m_Format

        var audioChannels = ReadCount(ref cursor, "m_AudioChannelCount", 2);
        cursor.Skip((long)audioChannels * 2);
        cursor.Align(4);

        var sampleRates = ReadCount(ref cursor, "m_AudioSampleRate", 4);
        cursor.Skip((long)sampleRates * 4);
        cursor.Align(4);

        var languages = ReadCount(ref cursor, "m_AudioLanguage", 4);
        for (var i = 0; i < languages; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _ = cursor.ReadAlignedString();
        }

        if (version.AtLeast(2020))
        {
            var shaders = ReadCount(ref cursor, "m_VideoShaders", PptrSize(fileVersion));
            cursor.Skip((long)shaders * PptrSize(fileVersion));
            cursor.Align(4);
        }

        var resourceSource = cursor.ReadAlignedString();
        var resourceOffset = cursor.ReadInt64();
        var resourceSize = cursor.ReadInt64();
        cursor.Skip(1); // m_HasSplitAlpha
        if (version.AtLeast(2020))
        {
            cursor.Skip(1); // m_sRGB
        }

        if (resourceSize < 0 || resourceOffset < 0)
        {
            throw new InvalidDataException($"VideoClip '{name}' has a negative resource offset or size.");
        }

        if (!string.IsNullOrEmpty(resourceSource))
        {
            if (cursor.Position != cursor.Length)
            {
                throw new InvalidDataException(
                    $"VideoClip layout consumed {cursor.Position} of {cursor.Length} bytes; " +
                    "the object does not match the known VideoClip layout.");
            }

            if (resourceSize == 0)
            {
                // Empty clips do not depend on the presence of an otherwise unused resource file.
                return new VideoClipView(null, resourceOffset, 0, name, originalPath, null);
            }

            cancellationToken.ThrowIfCancellationRequested();
            var external = externalResolver?.Invoke(resourceSource);
            if (external is null)
            {
                return new VideoClipView(null, resourceOffset, resourceSize, name, originalPath, resourceSource);
            }

            if (resourceOffset > external.Length || resourceSize > external.Length - resourceOffset)
            {
                throw new InvalidDataException(
                    $"VideoClip '{name}' resource range 0x{resourceOffset:X}+0x{resourceSize:X} " +
                    $"exceeds '{resourceSource}' length 0x{external.Length:X}.");
            }

            return new VideoClipView(external, resourceOffset, resourceSize, name, originalPath, null);
        }

        // No external file: the video bytes follow the object body.
        var dataOffset = cursor.Position;
        if (resourceSize > cursor.Remaining)
        {
            throw new InvalidDataException(
                $"VideoClip '{name}' inline data size 0x{resourceSize:X} exceeds " +
                $"the remaining 0x{cursor.Remaining:X} bytes.");
        }

        cursor.Skip(resourceSize);
        if (cursor.Position != cursor.Length)
        {
            throw new InvalidDataException(
                $"VideoClip layout consumed {cursor.Position} of {cursor.Length} bytes; " +
                "the object does not match the known VideoClip layout.");
        }

        return new VideoClipView(source, dataOffset, resourceSize, name, originalPath, null);
    }

    public long Export(string path, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        cancellationToken.ThrowIfCancellationRequested();
        if (DataSource is null)
        {
            throw new InvalidOperationException(
                $"VideoClip '{Name}' references missing resource '{MissingExternalSource}'.");
        }

        using var output = File.Create(path);
        new SourceSlice(DataSource, DataOffset, DataLength).CopyTo(output, cancellationToken);
        return output.Length;
    }

    private static int PptrSize(uint fileVersion) => fileVersion >= 14 ? 12 : 8;

    private static int ReadCount(ref SourceCursor cursor, string field, int elementSize)
    {
        var count = cursor.ReadInt32();
        if (count < 0)
        {
            throw new InvalidDataException($"Negative {field} count {count}.");
        }

        if (count > cursor.Remaining / elementSize)
        {
            throw new InvalidDataException(
                $"{field} count {count} exceeds the remaining payload at 0x{cursor.Position:X}.");
        }

        return count;
    }
}
