namespace UnityAssetExplorer.Core.IO;

/// <summary>Enforces a codec's declared output length. This is a format boundary, not a UAE quota.</summary>
internal sealed class ExpectedLengthWriteStream(
    Stream output, long expectedLength, CancellationToken cancellationToken = default) : Stream
{
    public long Written { get; private set; }
    public override bool CanRead => false;
    public override bool CanSeek => false;
    public override bool CanWrite => true;
    public override long Length => Written;
    public override long Position { get => Written; set => throw new NotSupportedException(); }
    public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));
    public override void Write(ReadOnlySpan<byte> buffer)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (buffer.Length > expectedLength - Written)
        {
            throw new InvalidDataException($"Codec output exceeds its declared length {expectedLength}.");
        }

        output.Write(buffer);
        Written += buffer.Length;
    }
    public void VerifyComplete()
    {
        if (Written != expectedLength)
        {
            throw new InvalidDataException($"Codec wrote {Written} bytes, expected {expectedLength}.");
        }
    }
    public override void Flush() => output.Flush();
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
}
