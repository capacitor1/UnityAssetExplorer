using System.Text;
using UnityAssetExplorer.Core.IO;

namespace UnityAssetExplorer.Core.Preview;

/// <summary>Full, lazily formatted hex view. It owns a source and never reads the entire object.</summary>
public sealed class PreviewBinaryDocument(IRandomAccessSource source) : IPreviewTextDocument
{
    private const int LineWidth = 16 + 2 + 48 + 2 + 16;
    private const string HexDigits = "0123456789ABCDEF";
    private readonly IRandomAccessSource _source = source ?? throw new ArgumentNullException(nameof(source));
    private readonly PreviewByteWindow _window = new(source);
    private readonly Lock _gate = new();
    private bool _disposed;
    public long LineCount => Math.Max(1, _source.Length / 16 + (_source.Length % 16 == 0 ? 0 : 1));
    public long MaxColumns => LineWidth;
    public long GetLineLength(long line)
    {
        if (line < 0 || line >= LineCount) throw new ArgumentOutOfRangeException(nameof(line));
        // FormatLine always emits the 16-byte hex area plus the separator and exactly `count`
        // ASCII bytes; the final short line is correspondingly shorter.
        var offset = checked(line * 16);
        var count = (int)Math.Min(16, _source.Length - offset);
        return 68 + count;
    }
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
                var text = FormatLine(firstLine + i);
                var start = (int)Math.Min(firstColumn, text.Length);
                result[i] = start == 0 && columns >= text.Length
                    ? text
                    : text.Substring(start, Math.Min(columns, text.Length - start));
            }
            return result;
        }
    }
    private string FormatLine(long line)
    {
        var offset = checked(line * 16);
        var count = (int)Math.Min(16, _source.Length - offset);
        Span<byte> buffer = stackalloc byte[16];
        _window.Read(offset, buffer[..count]);
        Span<char> text = stackalloc char[LineWidth];
        WriteHex(offset, text[..16]);
        text[16] = ' ';
        text[17] = ' ';
        var at = 18;
        for (var i = 0; i < 16; i++)
        {
            if (i < count)
            {
                text[at++] = HexDigits[buffer[i] >> 4];
                text[at++] = HexDigits[buffer[i] & 0xF];
            }
            else
            {
                text[at++] = ' ';
                text[at++] = ' ';
            }
            text[at++] = ' ';
        }
        text[at++] = ' ';
        text[at++] = ' ';
        for (var i = 0; i < count; i++)
            text[at++] = buffer[i] is >= 32 and < 127 ? (char)buffer[i] : '.';
        return new string(text[..at]);
    }

    private static void WriteHex(long value, Span<char> destination)
    {
        for (var i = destination.Length - 1; i >= 0; i--)
        {
            destination[i] = HexDigits[(int)(value & 0xF)];
            value >>= 4;
        }
    }
    public string ReadSelection(PreviewTextPosition start, PreviewTextPosition selectionEnd,
        CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (start.Line < 0 || start.Line >= LineCount)
                throw new ArgumentOutOfRangeException(nameof(start));
            if (selectionEnd.Line < 0 || selectionEnd.Line >= LineCount)
                throw new ArgumentOutOfRangeException(nameof(selectionEnd));
            if (start.CompareTo(selectionEnd) > 0) (start, selectionEnd) = (selectionEnd, start);
            var builder = new StringBuilder();
            for (var line = start.Line; line <= selectionEnd.Line; line++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var value = FormatLine(line);
                var from = line == start.Line ? (int)Math.Clamp(start.Column, 0, value.Length) : 0;
                var to = line == selectionEnd.Line ? (int)Math.Clamp(selectionEnd.Column, 0, value.Length) : value.Length;
                builder.Append(value.AsSpan(from, to - from));
                if (line != selectionEnd.Line) builder.AppendLine();
            }
            return builder.ToString();
        }
    }
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _source.Dispose();
        }
    }
}
