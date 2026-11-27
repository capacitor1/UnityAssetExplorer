using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;
using UnityAssetExplorer.Core.IO;
using UnityAssetExplorer.Core.IO.Cache;

namespace UnityAssetExplorer.Core.Preview;

/// <summary>
/// Streams display text and its 64-bit line index to routed storage. Newline normalization and
/// four-column tabs are display transformations only; asset exports remain byte-identical.
/// </summary>
public sealed class PreviewTextWriter : TextWriter
{
    private readonly RoutedCacheStream _text;
    private readonly RoutedCacheStream _lines;
    private readonly CancellationToken _cancellationToken;
    private long _lineCount = 1;
    private long _columns;
    private long _maxColumns;
    private bool _afterCarriageReturn;
    private bool _completed;

    public PreviewTextWriter(TempCache cache, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(cache);
        _cancellationToken = cancellationToken;
        _text = new(cache, "preview-text", expectedLength: null, cancellationToken: cancellationToken);
        _lines = new(cache, "preview-lines", expectedLength: null, cancellationToken: cancellationToken);
        WriteLineOffset(0);
    }

    public override Encoding Encoding => Encoding.Unicode;
    public override void Write(char value) => Write(MemoryMarshal.CreateReadOnlySpan(ref value, 1));
    public override void Write(string? value) => Write(value.AsSpan());
    public override void Write(char[] buffer, int index, int count) => Write(buffer.AsSpan(index, count));

    public override void Write(ReadOnlySpan<char> buffer)
    {
        if (_completed) throw new InvalidOperationException("Preview text was already completed.");
        while (!buffer.IsEmpty)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            if (_afterCarriageReturn)
            {
                _afterCarriageReturn = false;
                if (buffer[0] == '\n') { buffer = buffer[1..]; continue; }
            }
            var special = buffer.IndexOfAny('\r', '\n', '\t');
            var count = Math.Min(special < 0 ? buffer.Length : special, 16 << 10);
            if (count > 0)
            {
                WriteCharacters(buffer[..count]);
                _columns = checked(_columns + count);
                buffer = buffer[count..];
                continue;
            }
            var value = buffer[0];
            buffer = buffer[1..];
            if (value == '\t')
            {
                var spaces = 4 - (int)(_columns % 4);
                WriteCharacters("    ".AsSpan(0, spaces));
                _columns = checked(_columns + spaces);
            }
            else
            {
                WriteCharacters("\n");
                _maxColumns = Math.Max(_maxColumns, _columns);
                _columns = 0;
                _lineCount = checked(_lineCount + 1);
                WriteLineOffset(_text.Length / 2);
                _afterCarriageReturn = value == '\r';
            }
        }
    }

    private void WriteCharacters(ReadOnlySpan<char> value)
    {
        if (BitConverter.IsLittleEndian) _text.Write(MemoryMarshal.AsBytes(value));
        else _text.Write(Encoding.Unicode.GetBytes(value.ToArray()));
    }

    private void WriteLineOffset(long value)
    {
        Span<byte> bytes = stackalloc byte[8];
        BinaryPrimitives.WriteInt64LittleEndian(bytes, value);
        _lines.Write(bytes);
    }

    public PreviewTextDocument Complete()
    {
        _cancellationToken.ThrowIfCancellationRequested();
        if (_completed) throw new InvalidOperationException("Preview text was already completed.");
        _completed = true;
        var source = _text.Complete();
        try { return new(source, _lines.Complete(), _lineCount, Math.Max(_maxColumns, _columns)); }
        catch { source.Dispose(); throw; }
    }

    /// <summary>Decodes a source with BOM detection, fixed buffers and cancellation.</summary>
    public void CopyFrom(IRandomAccessSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        using var stream = new SourceReadStream(source, _cancellationToken);
        using var reader = new StreamReader(stream, Encoding.UTF8, true, 16 << 10);
        var buffer = new char[16 << 10];
        int count;
        while ((count = reader.Read(buffer)) != 0) Write(buffer.AsSpan(0, count));
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { _text.Dispose(); _lines.Dispose(); }
        base.Dispose(disposing);
    }
}

