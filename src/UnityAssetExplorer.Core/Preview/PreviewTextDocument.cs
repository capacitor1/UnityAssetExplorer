using System.Buffers.Binary;
using System.Text;
using UnityAssetExplorer.Core.IO;

namespace UnityAssetExplorer.Core.Preview;

/// <summary>A position in the displayed text. Lines and columns are zero-based, never truncated.</summary>
public readonly record struct PreviewTextPosition(long Line, long Column) : IComparable<PreviewTextPosition>
{
    public static bool operator <(PreviewTextPosition left, PreviewTextPosition right) => left.CompareTo(right) < 0;
    public static bool operator <=(PreviewTextPosition left, PreviewTextPosition right) => left.CompareTo(right) <= 0;
    public static bool operator >(PreviewTextPosition left, PreviewTextPosition right) => left.CompareTo(right) > 0;
    public static bool operator >=(PreviewTextPosition left, PreviewTextPosition right) => left.CompareTo(right) >= 0;
    public int CompareTo(PreviewTextPosition other)
    {
        var comparison = Line.CompareTo(other.Line);
        return comparison != 0 ? comparison : Column.CompareTo(other.Column);
    }
}

/// <summary>
/// Random-access text backed by small resident buffers or session files. Only the requested
/// viewport is read; even a single very long line does not have to become a CLR string.
/// The document owns its sources, not the cache directory containing them.
/// </summary>
public sealed class PreviewTextDocument : IPreviewTextDocument
{
    private readonly IRandomAccessSource _text;
    private readonly IRandomAccessSource _lines;
    private readonly PreviewByteWindow _window;
    private readonly PreviewByteWindow _linesWindow;
    private readonly byte[] _decode = new byte[16 << 10];
    private readonly Lock _gate = new();
    private bool _disposed;

    internal PreviewTextDocument(IRandomAccessSource text, IRandomAccessSource lines,
        long lineCount, long maxColumns)
    {
        _text = text;
        _lines = lines;
        _window = new(text);
        _linesWindow = new(lines);
        LineCount = lineCount;
        MaxColumns = maxColumns;
    }

    /// <summary>Small resident document for diagnostics/dump text that already exists as a string.</summary>
    public static PreviewTextDocument FromString(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        text = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        var offsets = new List<long> { 0 };
        var maxColumns = 0L;
        var lineStart = 0;
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] != '\n') continue;
            var end = i;
            if (end > lineStart && text[end - 1] == '\r') end--;
            maxColumns = Math.Max(maxColumns, end - lineStart);
            offsets.Add(i + 1);
            lineStart = i + 1;
        }
        maxColumns = Math.Max(maxColumns, text.Length - lineStart);
        var lineBytes = new byte[Core.IO.Buffers.ArrayCapacity.Length(checked((long)offsets.Count * sizeof(long)))];
        for (var i = 0; i < offsets.Count; i++)
            BinaryPrimitives.WriteInt64LittleEndian(lineBytes.AsSpan(i * sizeof(long)), offsets[i]);
        var textBytes = Encoding.Unicode.GetBytes(text);
        return new(new MemorySource(textBytes, textBytes.Length, "preview-dump-text"),
            new MemorySource(lineBytes, lineBytes.Length, "preview-dump-lines"), offsets.Count, maxColumns);
    }

    public long LineCount { get; }
    public long MaxColumns { get; }
    public long StorageLength => _text.Length;

    /// <summary>Reads a display window, not a prefix limit on the document.</summary>
    public string[] ReadWindow(long firstLine, long firstColumn, int lineCount, int columns,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(firstLine);
        ArgumentOutOfRangeException.ThrowIfNegative(firstColumn);
        ArgumentOutOfRangeException.ThrowIfNegative(lineCount);
        ArgumentOutOfRangeException.ThrowIfNegative(columns);
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var count = (int)Math.Min(lineCount, Math.Max(0, LineCount - firstLine));
            var result = new string[count];
            for (var i = 0; i < count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var (offset, length) = LineRange(firstLine + i);
                var start = Math.Min(firstColumn, length);
                var chars = (int)Math.Min(columns, length - start);
                var byteCount = checked(chars * 2);
                var bytes = byteCount <= _decode.Length ? _decode.AsSpan(0, byteCount) : new byte[byteCount];
                _window.Read(checked((offset + start) * 2), bytes);
                // NUL stays in storage/copy; make it visible instead of letting GDI stop the line.
                result[i] = Encoding.Unicode.GetString(bytes).Replace('\0', '\u2400');
            }
            return result;
        }
    }

    public long GetLineLength(long line)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return LineRange(line).Length;
        }
    }

    /// <summary>
    /// Materializes only an explicit clipboard selection. CLR string capacity is the sole size
    /// boundary here; ordinary scrolling uses <see cref="ReadWindow"/> instead.
    /// </summary>
    public string ReadSelection(PreviewTextPosition start, PreviewTextPosition selectionEnd,
        CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (start.CompareTo(selectionEnd) > 0) (start, selectionEnd) = (selectionEnd, start);
            var first = LineRange(start.Line);
            var last = LineRange(selectionEnd.Line);
            var from = first.Offset + Math.Clamp(start.Column, 0, first.Length);
            var to = last.Offset + Math.Clamp(selectionEnd.Column, 0, last.Length);
            using var stream = new SourceReadStream(_text.Slice(checked(from * 2), checked((to - from) * 2)),
                cancellationToken);
            using var reader = new StreamReader(stream, Encoding.Unicode, false, 16 << 10);
            var builder = new StringBuilder();
            var buffer = new char[16 << 10];
            int count;
            while ((count = reader.Read(buffer)) != 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                builder.Append(buffer, 0, count);
            }
            return builder.ToString();
        }
    }

    private (long Offset, long Length) LineRange(long line)
    {
        if (line < 0 || line >= LineCount) throw new ArgumentOutOfRangeException(nameof(line));
        Span<byte> offsets = stackalloc byte[16];
        var count = line + 1 < LineCount ? 16 : 8;
        _linesWindow.Read(checked(line * 8), offsets[..count]);
        var start = BinaryPrimitives.ReadInt64LittleEndian(offsets);
        var end = count == 16 ? BinaryPrimitives.ReadInt64LittleEndian(offsets[8..]) - 1 : _text.Length / 2;
        return (start, end - start);
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _text.Dispose();
            _lines.Dispose();
        }
    }
}
