using System.Buffers;
using Microsoft.Win32.SafeHandles;

namespace UnityAssetExplorer.Core.IO.Cache;

public sealed partial class TempCache
{
    private readonly AsyncLocal<ReadWindowState?> _readWindow = new();
    private readonly HashSet<ReadWindowState> _readWindows = [];

    /// <summary>
    /// Binds a worker-owned optional VFS read window to this execution flow. The default 64 KiB is
    /// an I/O strategy, not an entry/resource limit. Await asynchronous reads and dispose nested
    /// scopes in reverse order. RAM reads and calls outside a scope keep their original paths.
    /// </summary>
    public ReadWindowScope EnterReadWindow(int windowSize = 64 * 1024, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(windowSize);
        cancellationToken.ThrowIfCancellationRequested();
        return new ReadWindowScope(this, windowSize, cancellationToken);
    }

    /// <summary>A single worker's execution-flow binding and non-owning, committed-entry read window.</summary>
    public sealed class ReadWindowScope : IDisposable
    {
        private readonly ReadWindowState _state;
        private bool _disposed;

        internal ReadWindowScope(TempCache cache, int windowSize, CancellationToken cancellationToken)
        {
            _state = new ReadWindowState(cache, cache._readWindow.Value, windowSize, cancellationToken);
            lock (cache._gate)
            {
                ObjectDisposedException.ThrowIf(cache._disposed, cache);
                cancellationToken.ThrowIfCancellationRequested();
                cache._readWindows.Add(_state);
            }
            cache._readWindow.Value = _state;
        }

        /// <summary>Actual non-empty RandomAccess read calls made by this scope, including optional tail reads.</summary>
        public long PhysicalReadCount => _state.PhysicalReadCount;
        /// <summary>Requests served completely by previously read window bytes.</summary>
        public long WindowHitCount => _state.WindowHitCount;
        /// <summary>Actual bytes returned by physical reads, not requested or estimated bytes.</summary>
        public long PhysicalBytesRead => _state.PhysicalBytesRead;

        /// <summary>
        /// Nonblocking retirement, including from another execution flow. Never returns an active
        /// read's buffer to the pool. Inherited retired bindings safely use the original read path.
        /// </summary>
        public void Retire() => _state.Retire();

        public void Dispose()
        {
            if (_disposed) return;
            var cache = _state.Cache;
            if (!ReferenceEquals(cache._readWindow.Value, _state))
                throw new InvalidOperationException("Read-window scopes must be disposed in reverse order by their owning worker.");
            cache._readWindow.Value = _state.Previous;
            _state.Retire();
            lock (cache._gate) cache._readWindows.Remove(_state);
            _disposed = true;
        }
    }

    // Called only by the existing cold Dispose path while its metadata gate is held. A busy
    // reader performs its own deferred buffer release after the I/O/copy actually completes.
    private void RetireReadWindows()
    {
        foreach (var state in _readWindows) state.Retire();
        _readWindows.Clear();
    }

    private sealed class ReadWindowState(TempCache cache, ReadWindowState? previous, int windowSize,
        CancellationToken cancellationToken)
    {
        private const int Busy = 1;
        private const int Retired = 2;
        private int _useState;
        private byte[]? _buffer;
        private bool _pooled;
        private ReadState? _identity;
        private long _offset;
        private int _valid;
        private long _physicalReads, _hits, _physicalBytes;

        public TempCache Cache => cache;
        public ReadWindowState? Previous => previous;
        public long PhysicalReadCount => Volatile.Read(ref _physicalReads);
        public long WindowHitCount => Volatile.Read(ref _hits);
        public long PhysicalBytesRead => Volatile.Read(ref _physicalBytes);

        public void CheckCancellation()
        {
            if (!cancellationToken.IsCancellationRequested) return;
            Retire();
            cancellationToken.ThrowIfCancellationRequested();
        }

        private bool TryEnterUse() => Interlocked.CompareExchange(ref _useState, Busy, 0) == 0;

        private void ExitUse()
        {
            if (Interlocked.CompareExchange(ref _useState, 0, Busy) == Busy) return;
            // Retirement raced an admitted read; this reader is the only buffer user.
            Interlocked.Exchange(ref _useState, Retired);
            ReleaseBuffer();
        }

        public void Retire()
        {
            while (true)
            {
                var state = Volatile.Read(ref _useState);
                if ((state & Retired) != 0) return;
                if (Interlocked.CompareExchange(ref _useState, state | Retired, state) != state) continue;
                if ((state & Busy) == 0) ReleaseBuffer();
                return;
            }
        }

        private void ReleaseBuffer()
        {
            _identity = null;
            _valid = 0;
            var buffer = Interlocked.Exchange(ref _buffer, null);
            if (_pooled && buffer is { Length: <= 1 << 20 }) ArrayPool<byte>.Shared.Return(buffer);
        }

        private byte[] EnsureBuffer()
        {
            if (_buffer is { } existing) return existing;
            _pooled = windowSize <= 1 << 20;
            return _buffer = _pooled ? ArrayPool<byte>.Shared.Rent(windowSize) : new byte[windowSize];
        }

        private bool TryCopy(ReadState state, long offset, Span<byte> destination)
        {
            if (!ReferenceEquals(_identity, state) || offset < _offset) return false;
            var relative = offset - _offset;
            if (relative > _valid || destination.Length > _valid - relative) return false;
            _buffer!.AsSpan((int)relative, destination.Length).CopyTo(destination);
            _hits++;
            return true;
        }

        private void Publish(ReadState state, long offset, int count)
        {
            _offset = offset;
            _valid = count;
            _identity = state;
        }

        private int ReadPhysical(SafeFileHandle handle, Span<byte> destination, long offset)
        {
            _physicalReads++;
            var count = RandomAccess.Read(handle, destination, offset);
            _physicalBytes += count;
            return count;
        }

        private async ValueTask<int> ReadPhysicalAsync(SafeFileHandle handle, Memory<byte> destination, long offset,
            CancellationToken token)
        {
            _physicalReads++;
            var count = await RandomAccess.ReadAsync(handle, destination, offset, token).ConfigureAwait(false);
            _physicalBytes += count;
            return count;
        }

        public bool TryRead(CacheSource source, ReadState state, long offset, Span<byte> destination, out int count)
        {
            CheckCancellation();
            count = 0;
            // Overlapping use is outside the single-owner scope contract. Keep the original
            // source's concurrency semantics rather than corrupting/reusing another reader's buffer.
            if (!TryEnterUse()) return false;
            try
            {
                if (destination.IsEmpty) return true;
                if (TryCopy(state, offset, destination)) { count = destination.Length; return true; }
                var handle = state.Block!.GetReadHandle();
                var physical = checked(state.Offset + offset);
                if (destination.Length > windowSize)
                {
                    count = ReadPhysical(handle, destination, physical);
                    return true;
                }
                _identity = null;
                _valid = 0;
                var buffer = EnsureBuffer();
                // Only this exact requested I/O can determine a requested error or short read.
                count = ReadPhysical(handle, buffer.AsSpan(0, destination.Length), physical);
                var available = (int)Math.Min(windowSize, state.Length - offset);
                var valid = count;
                if (count == destination.Length && count < available && (Volatile.Read(ref _useState) & Retired) == 0)
                {
                    try
                    {
                        CheckCancellation();
                        valid += ReadPhysical(handle, buffer.AsSpan(count, available - count), checked(physical + count));
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        // A tail fault does not turn a successful, readable request into failure.
                        // A later request to that tail still performs real I/O and can fail normally.
                    }
                }
                CheckCancellation();
                _ = source.GetReadState();
                Publish(state, offset, valid);
                buffer.AsSpan(0, count).CopyTo(destination);
                return true;
            }
            finally { ExitUse(); }
        }

        public bool TryReadAsync(CacheSource source, ReadState state, long offset, Memory<byte> destination,
            CancellationToken token, out ValueTask<int> result)
        {
            CheckCancellation();
            result = default;
            if (!TryEnterUse()) return false;
            result = ReadAsyncCore(source, state, offset, destination, token);
            return true;
        }

        private CancellationTokenSource? LinkCancellation(CancellationToken token, out CancellationToken effective)
        {
            if (!cancellationToken.CanBeCanceled || token == cancellationToken) { effective = token; return null; }
            if (!token.CanBeCanceled) { effective = cancellationToken; return null; }
            var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, token);
            effective = linked.Token;
            return linked;
        }

        private async ValueTask<int> ReadAsyncCore(CacheSource source, ReadState state, long offset,
            Memory<byte> destination, CancellationToken token)
        {
            try
            {
                using var linked = LinkCancellation(token, out var effective);
                effective.ThrowIfCancellationRequested();
                if (destination.IsEmpty) return 0;
                if (TryCopy(state, offset, destination.Span)) return destination.Length;
                var handle = state.Block!.GetReadHandle();
                var physical = checked(state.Offset + offset);
                if (destination.Length > windowSize)
                    return await ReadPhysicalAsync(handle, destination, physical, effective).ConfigureAwait(false);
                _identity = null;
                _valid = 0;
                var buffer = EnsureBuffer();
                var count = await ReadPhysicalAsync(handle, buffer.AsMemory(0, destination.Length), physical, effective).ConfigureAwait(false);
                var available = (int)Math.Min(windowSize, state.Length - offset);
                var valid = count;
                if (count == destination.Length && count < available && (Volatile.Read(ref _useState) & Retired) == 0)
                {
                    try
                    {
                        effective.ThrowIfCancellationRequested();
                        valid += await ReadPhysicalAsync(handle, buffer.AsMemory(count, available - count),
                            checked(physical + count), effective).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                }
                effective.ThrowIfCancellationRequested();
                _ = source.GetReadState();
                Publish(state, offset, valid);
                buffer.AsSpan(0, count).CopyTo(destination.Span);
                return count;
            }
            catch (OperationCanceledException)
            {
                Retire();
                throw;
            }
            finally { ExitUse(); }
        }
    }
}
