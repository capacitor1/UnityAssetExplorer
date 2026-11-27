using System.Buffers;
using UnityAssetExplorer.Core.Diagnostics;

namespace UnityAssetExplorer.Core.IO.Cache;

public sealed partial class TempCache
{
    private sealed class CacheSource(TempCache cache, Entry entry) : IRandomAccessSource
    {
        private int _disposed;
        public string Name => entry.Key;

        /// <summary>
        /// Never silently report an empty view: a released entry is a use-after-dispose, and
        /// callers that size loops/buffers from this value would truncate output without error.
        /// </summary>
        public long Length => entry.Published?.Length
            ?? throw new ObjectDisposedException(nameof(CacheSource), "The cache entry is no longer readable.");
        public int Read(long offset, Span<byte> destination)
        {
            var state = GetReadState();
            SourceGuard.ValidateRead(offset, destination.Length, state.Length);
            var count = (int)Math.Min(destination.Length, state.Length - offset);
            var window = cache._readWindow.Value;
            window?.CheckCancellation();
            if (window is not null && window.TryRead(this, state, offset, destination[..count], out var buffered)) return buffered;
            var handle = state.Block!.GetReadHandle();
            return RandomAccess.Read(handle, destination[..count], checked(state.Offset + offset));
        }
        public ValueTask<int> ReadAsync(long offset, Memory<byte> destination, CancellationToken cancellationToken = default)
        {
            var state = GetReadState();
            cancellationToken.ThrowIfCancellationRequested();
            SourceGuard.ValidateRead(offset, destination.Length, state.Length);
            var count = (int)Math.Min(destination.Length, state.Length - offset);
            var window = cache._readWindow.Value;
            window?.CheckCancellation();
            if (window is not null && window.TryReadAsync(this, state, offset, destination[..count], cancellationToken, out var buffered)) return buffered;
            var handle = state.Block!.GetReadHandle();
            return RandomAccess.ReadAsync(handle, destination[..count], checked(state.Offset + offset), cancellationToken);
        }
        public ReadState GetReadState()
        {
            var state = entry.Published;
            ObjectDisposedException.ThrowIf(
                Volatile.Read(ref _disposed) != 0 || cache._disposed || entry.Released || state is null, this);
            return state;
        }
        public IRandomAccessSource Slice(long offset, long length, string? name = null) => new SourceSlice(this, offset, length, name);
        public void Dispose() { if (Interlocked.Exchange(ref _disposed, 1) == 0) cache.ReleaseLease(entry); }
    }

    private sealed class CacheWriteStream : Stream
    {
        private readonly TempCache _cache;
        private readonly Entry _entry;
        private byte[]? _buffer;
        private readonly int _bufferSize;
        private bool _pooledBuffer;
        private readonly long? _expectedLength;
        private readonly CancellationToken _cancellationToken;
        private long _length, _flushed, _attempted;
        private int _used;
        private int _disposed;
        private bool _failed;
        public CacheWriteStream(TempCache cache, Entry entry, int bufferSize, long? expectedLength,
            CancellationToken cancellationToken)
        {
            _cache = cache; _entry = entry;
            _bufferSize = expectedLength is > 0 ? (int)Math.Min(bufferSize, expectedLength.Value) : bufferSize;
            _expectedLength = expectedLength; _cancellationToken = cancellationToken;
        }
        public Entry Entry => _entry;
        public bool IsOwnedBy(TempCache cache) => ReferenceEquals(_cache, cache);
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => Volatile.Read(ref _disposed) == 0 && !_failed && !_cache._disposed && !_entry.Removed;
        public override long Length => _length;
        public override long Position { get => _length; set => throw new NotSupportedException(); }
        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));
        public override void Write(ReadOnlySpan<byte> bytes)
        {
            ValidateWritable();
            try
            {
                _cancellationToken.ThrowIfCancellationRequested();
                var next = ValidateLength(bytes.Length);
                while (!bytes.IsEmpty)
                {
                    _cancellationToken.ThrowIfCancellationRequested();
                    if (_used == 0 && bytes.Length >= _bufferSize)
                    {
                        WriteDirect(bytes);
                        bytes = []; continue;
                    }
                    EnsureBuffer();
                    var count = Math.Min(bytes.Length, _bufferSize - _used);
                    bytes[..count].CopyTo(_buffer!.AsSpan(_used)); bytes = bytes[count..]; _used += count;
                    if (_used == _bufferSize) FlushBuffer();
                }
                _length = next;
            }
            catch { _failed = true; throw; }
        }
        public override void WriteByte(byte value)
        {
            Span<byte> one = stackalloc byte[1]; one[0] = value; Write(one);
        }
        public override void Flush()
        {
            ValidateWritable();
            try { _cancellationToken.ThrowIfCancellationRequested(); FlushBuffer(); }
            catch { _failed = true; throw; }
        }
        private void ValidateWritable()
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0 || _cache._disposed || _entry.Removed, this);
            if (_failed) throw new InvalidOperationException("The cache writer failed and cannot be committed.");
        }

        private long ValidateLength(int count)
        {
            var next = checked(_length + count);
            var extentEnd = checked(_entry.Offset + next);
            if (extentEnd > MaxSingleCacheFileBytes)
                throw new SystemCapacityException(
                    $"Cache key '{_entry.Key}' would end at {extentEnd} bytes; one cache file is limited to {MaxSingleCacheFileBytes} bytes (16 TB).");
            if (_expectedLength is { } expected && next > expected)
                throw new InvalidDataException($"Cache key '{_entry.Key}' at offset {_entry.Offset}: writer exceeded the format's declared output length {expected}.");
            return next;
        }

        private void EnsureBuffer()
        {
            if (_buffer is not null) return;
            _pooledBuffer = _bufferSize <= 1 << 20;
            _buffer = _pooledBuffer ? ArrayPool<byte>.Shared.Rent(_bufferSize) : new byte[_bufferSize];
        }

        private void WriteDirect(ReadOnlySpan<byte> bytes)
        {
            var next = checked(_flushed + bytes.Length);
            _attempted = Math.Max(_attempted, next);
            RandomAccess.Write(_entry.Block!.Handle, bytes, checked(_entry.Offset + _flushed));
            _flushed = next;
        }
        private void FlushBuffer()
        {
            if (_used == 0) return;
            _cancellationToken.ThrowIfCancellationRequested();
            WriteDirect(_buffer!.AsSpan(0, _used));
            _used = 0;
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            => WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> bytes, CancellationToken cancellationToken = default)
        {
            ValidateWritable();
            try
            {
                using var linked = LinkCancellation(cancellationToken, out var effective);
                effective.ThrowIfCancellationRequested();
                var next = ValidateLength(bytes.Length);
                while (!bytes.IsEmpty)
                {
                    effective.ThrowIfCancellationRequested();
                    if (_used == 0 && bytes.Length >= _bufferSize)
                    {
                        await WriteDirectAsync(bytes, effective).ConfigureAwait(false);
                        bytes = ReadOnlyMemory<byte>.Empty; continue;
                    }
                    EnsureBuffer();
                    var count = Math.Min(bytes.Length, _bufferSize - _used);
                    bytes.Span[..count].CopyTo(_buffer!.AsSpan(_used));
                    bytes = bytes[count..]; _used += count;
                    if (_used == _bufferSize) await FlushBufferAsync(effective).ConfigureAwait(false);
                }
                _length = next;
            }
            catch { _failed = true; throw; }
        }

        public override async Task FlushAsync(CancellationToken cancellationToken)
        {
            ValidateWritable();
            try
            {
                using var linked = LinkCancellation(cancellationToken, out var effective);
                effective.ThrowIfCancellationRequested();
                await FlushBufferAsync(effective).ConfigureAwait(false);
            }
            catch { _failed = true; throw; }
        }

        private CancellationTokenSource? LinkCancellation(CancellationToken cancellationToken, out CancellationToken effective)
        {
            if (!_cancellationToken.CanBeCanceled || cancellationToken == _cancellationToken)
            {
                effective = cancellationToken;
                return null;
            }
            if (!cancellationToken.CanBeCanceled)
            {
                effective = _cancellationToken;
                return null;
            }
            var linked = CancellationTokenSource.CreateLinkedTokenSource(_cancellationToken, cancellationToken);
            effective = linked.Token;
            return linked;
        }

        private async ValueTask WriteDirectAsync(ReadOnlyMemory<byte> bytes, CancellationToken cancellationToken)
        {
            var next = checked(_flushed + bytes.Length);
            _attempted = Math.Max(_attempted, next);
            await RandomAccess.WriteAsync(_entry.Block!.Handle, bytes, checked(_entry.Offset + _flushed), cancellationToken).ConfigureAwait(false);
            _flushed = next;
        }

        private async ValueTask FlushBufferAsync(CancellationToken cancellationToken)
        {
            if (_used == 0) return;
            cancellationToken.ThrowIfCancellationRequested();
            await WriteDirectAsync(_buffer!.AsMemory(0, _used), cancellationToken).ConfigureAwait(false);
            _used = 0;
        }

        private bool MustAbort => _failed || _entry.Removed || _cache._disposed;

        // Cleanup failures must never replace the exception that actually broke the write.
        private void AbortQuietly()
        {
            try { _cache.Abort(_entry, _attempted); }
            catch { }
        }

        private void ValidateCompletion()
        {
            _cancellationToken.ThrowIfCancellationRequested();
            if (_expectedLength is { } expected && _length != expected)
                throw new InvalidDataException($"Cache key '{_entry.Key}' at offset {_entry.Offset}: writer emitted {_length} bytes; format declares {expected}.");
        }

        private void ReleaseBuffer()
        {
            if (_pooledBuffer && _buffer is { } buffer && buffer.Length <= 1 << 20) ArrayPool<byte>.Shared.Return(buffer);
            _buffer = null;
        }
        protected override void Dispose(bool disposing)
        {
            if (disposing && Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                try
                {
                    if (MustAbort) _cache.Abort(_entry, _attempted);
                    else
                    {
                        // Cancellation still aborts a fully flushed/direct write, including empty entries.
                        _cancellationToken.ThrowIfCancellationRequested();
                        FlushBuffer();
                        ValidateCompletion();
                        _cache.Commit(_entry, _length, _cancellationToken);
                    }
                }
                catch { AbortQuietly(); throw; }
                finally { ReleaseBuffer(); }
            }
            base.Dispose(disposing);
        }

        public override async ValueTask DisposeAsync()
        {
            var firstDispose = Interlocked.Exchange(ref _disposed, 1) == 0;
            try
            {
                if (!firstDispose) return;
                if (MustAbort) _cache.Abort(_entry, _attempted);
                else
                {
                    _cancellationToken.ThrowIfCancellationRequested();
                    await FlushBufferAsync(_cancellationToken).ConfigureAwait(false);
                    ValidateCompletion();
                    _cache.Commit(_entry, _length, _cancellationToken);
                }
            }
            catch { if (firstDispose) AbortQuietly(); throw; }
            finally
            {
                if (firstDispose) ReleaseBuffer();
                await base.DisposeAsync().ConfigureAwait(false);
                GC.SuppressFinalize(this);
            }
        }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }
}
