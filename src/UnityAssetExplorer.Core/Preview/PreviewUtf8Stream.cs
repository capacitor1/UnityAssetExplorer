using System.Text;

namespace UnityAssetExplorer.Core.Preview;

/// <summary>A caller-owned streaming UTF-8 sink for existing JSON writers, without an interim byte array.</summary>
internal sealed class PreviewUtf8Stream(PreviewTextWriter destination) : Stream
{
    private readonly Decoder _decoder = new UTF8Encoding(false, true).GetDecoder();
    private readonly char[] _characters = new char[16 << 10];
    private bool _tailFlushed;
    public override bool CanRead => false;
    public override bool CanSeek => false;
    public override bool CanWrite => true;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));
    public override void Write(ReadOnlySpan<byte> buffer)
    {
        while (!buffer.IsEmpty)
        {
            _decoder.Convert(buffer, _characters, false, out var used, out var chars, out _);
            destination.Write(_characters.AsSpan(0, chars));
            buffer = buffer[used..];
        }
    }
    public override void Flush() { }
    /// <summary>Emits the decoder tail; callers invoke it once on the success path so errors surface here.</summary>
    internal void FlushTail()
    {
        if (_tailFlushed) return;
        _tailFlushed = true;
        var count = _decoder.GetChars([], _characters, true);
        if (count != 0) destination.Write(_characters.AsSpan(0, count));
    }
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            // Dispose must not mask an exception already unwinding; FlushTail reports the real error.
            try { FlushTail(); }
            catch (DecoderFallbackException) { }
        }
        base.Dispose(disposing);
    }
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
}
