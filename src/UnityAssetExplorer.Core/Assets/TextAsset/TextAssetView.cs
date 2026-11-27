using System.Buffers;
using System.Text;
using UnityAssetExplorer.Core.IO;
using UnityAssetExplorer.Core.IO.Buffers;
using UnityAssetExplorer.Core.Plugins;
using UnityAssetExplorer.Core.Session;

namespace UnityAssetExplorer.Core.Assets.TextAsset;

/// <summary>
/// A TextAsset body. The script bytes are not copied until the caller asks for them, so a
/// large text asset can be streamed straight to disk.
/// </summary>
public sealed class TextAssetView
{
    private readonly IRandomAccessSource _objectSource;
    private readonly long _scriptOffset;

    private TextAssetView(string name, IRandomAccessSource objectSource, long scriptOffset, long scriptLength)
    {
        Name = name;
        _objectSource = objectSource;
        _scriptOffset = scriptOffset;
        ScriptLength = scriptLength;
    }

    public string Name { get; }

    public long ScriptLength { get; }

    /// <summary>A borrowed view of the full script bytes, for streamed preview and export.</summary>
    public IRandomAccessSource OpenScript() => _objectSource.Slice(_scriptOffset, ScriptLength);

    public static TextAssetView Read(AssetEntry entry, CancellationToken cancellationToken = default)
        => AssetReadDispatcher.Read(entry, () => ReadStandard(entry, cancellationToken), cancellationToken);

    public static TextAssetView ReadStandard(AssetEntry entry, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);

        if (entry.ClassId != (int)Formats.SerializedFile.ClassId.TextAsset)
        {
            throw new InvalidDataException($"Object {entry.PathId} is not a TextAsset.");
        }

        var source = entry.Open();
        var order = entry.File.Index.Header.Endianess == 0 ? ByteOrder.LittleEndian : ByteOrder.BigEndian;
        var cursor = new SourceCursor(source, 0, source.Length, order, cancellationToken: cancellationToken);

        if (entry.File.TargetPlatform == -2)
        {
            cursor.Skip(4); // m_ObjectHideFlags
            var pptrSize = 4 + (entry.File.Index.Header.Version < 14 ? 4 : 8);
            cursor.Skip(pptrSize * 2L);
        }

        var name = cursor.ReadAlignedString();
        var scriptLength = cursor.ReadInt32();
        if (scriptLength < 0 || scriptLength > cursor.Remaining)
        {
            throw new InvalidDataException(
                $"TextAsset '{name}' script length {scriptLength} exceeds object size {source.Length}.");
        }

        var scriptOffset = cursor.Position;
        return new TextAssetView(name, source, scriptOffset, scriptLength);
    }

    /// <summary>Copies the script to <paramref name="destination"/> without materializing it.</summary>
    public void CopyTo(Stream destination)
    {
        ArgumentNullException.ThrowIfNull(destination);

        var buffer = ArrayPool<byte>.Shared.Rent(1 << 16);
        try
        {
            var copied = 0L;
            while (copied < ScriptLength)
            {
                var count = (int)Math.Min(buffer.Length, ScriptLength - copied);
                _objectSource.ReadExactly(_scriptOffset + copied, buffer.AsSpan(0, count));
                destination.Write(buffer, 0, count);
                copied += count;
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    /// <summary>Materializes the script only on explicit request; the only size boundary is the CLR array.</summary>
    public byte[] ReadAllBytes()
    {
        var result = new byte[ArrayCapacity.Length(ScriptLength)];
        _objectSource.ReadExactly(_scriptOffset, result);
        return result;
    }

    public string ReadText(Encoding? encoding = null)
        => (encoding ?? Encoding.UTF8).GetString(ReadAllBytes());

    /// <summary>Reads at most <paramref name="destination"/> bytes from the start of the script.</summary>
    public int ReadPrefix(Span<byte> destination)
    {
        var count = (int)Math.Min(destination.Length, ScriptLength);
        if (count > 0)
        {
            _objectSource.ReadExactly(_scriptOffset, destination[..count]);
        }

        return count;
    }

    public long Export(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        var directory = Path.GetDirectoryName(Path.GetFullPath(path));
        if (directory is not null)
        {
            Directory.CreateDirectory(directory);
        }

        using var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16);
        CopyTo(stream);
        stream.Flush();
        return stream.Length;
    }
}
