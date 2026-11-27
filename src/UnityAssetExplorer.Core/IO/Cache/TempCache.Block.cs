using Microsoft.Win32.SafeHandles;

namespace UnityAssetExplorer.Core.IO.Cache;

public sealed partial class TempCache
{
    private sealed class Block : IDisposable
    {
        private readonly Lock _handleGate = new();
        private readonly Lazy<SafeFileHandle> _primary;
        private readonly SafeFileHandle?[]? _readers;
        private readonly bool[]? _openingReaders;
        private readonly ManualResetEventSlim _opensIdle = new(initialState: true);
        private readonly long _initialLength;
        private SafeFileHandle? _openedPrimary;
        private volatile bool _closed;
        private volatile bool _ownsFile;
        private int _openingHandles;
        private int _nextReader;

        public Block(string path, int laneIndex, long initialLength, int readStreamCount)
        {
            Path = path;
            LaneIndex = laneIndex;
            _initialLength = initialLength;
            _primary = new Lazy<SafeFileHandle>(OpenPrimary);
            if (readStreamCount > 0)
            {
                _readers = new SafeFileHandle?[readStreamCount];
                _openingReaders = new bool[readStreamCount];
            }
        }

        public string Path { get; }
        public int LaneIndex { get; }
        public bool OwnsFile => _ownsFile;
        public long End;
        public int LiveEntries;
        public Entry? GrowingEntry;
        public bool Retired, Detached;

        public SafeFileHandle Handle
        {
            get
            {
                ObjectDisposedException.ThrowIf(_closed, this);
                return _primary.Value;
            }
        }

        public void PrepareExtent(long offset, long? expectedLength)
        {
            var handle = Handle;
            if (expectedLength is > 0)
            {
                var end = checked(offset + expectedLength.Value);
                if (end > _initialLength)
                {
                    // A tail byte belongs solely to the not-yet-exposed reserved extent. Unlike
                    // SetLength, writing it cannot shrink a growing neighbor or a later reservation.
                    Span<byte> zero = stackalloc byte[1];
                    zero.Clear();
                    RandomAccess.Write(handle, zero, end - 1);
                }
            }
        }

        private SafeFileHandle OpenPrimary()
        {
            lock (_handleGate)
            {
                ObjectDisposedException.ThrowIf(_closed, this);
                BeginOpen();
            }
            SafeFileHandle? created = null;
            try
            {
                created = File.OpenHandle(Path, FileMode.CreateNew, FileAccess.ReadWrite,
                    FileShare.Read | FileShare.Delete, FileOptions.RandomAccess);
                _ownsFile = true;
                // No writer can get the handle until initialization completes, so this cannot
                // truncate a parallel write. Later growth never calls SetLength.
                if (_initialLength > 0) RandomAccess.SetLength(created, _initialLength);
                lock (_handleGate)
                {
                    ObjectDisposedException.ThrowIf(_closed, this);
                    _openedPrimary = created;
                }
                var result = created;
                created = null;
                return result;
            }
            finally
            {
                created?.Dispose();
                lock (_handleGate) EndOpen();
            }
        }

        /// <summary>Round-robin selection; populated slots have no lock on the read hot path.</summary>
        public SafeFileHandle GetReadHandle()
        {
            ObjectDisposedException.ThrowIf(_closed, this);
            var readers = _readers;
            if (readers is null) return Handle;
            var index = (int)((uint)Interlocked.Increment(ref _nextReader) % (uint)readers.Length);
            return Volatile.Read(ref readers[index]) ?? CreateReadHandle(index);
        }

        private SafeFileHandle CreateReadHandle(int index)
        {
            var primary = Handle;
            lock (_handleGate)
            {
                ObjectDisposedException.ThrowIf(_closed, this);
                var existing = _readers![index];
                if (existing is not null) return existing;
                // A concurrent first read can use the primary instead of opening the same slot
                // twice or waiting for filesystem I/O while holding a metadata lock.
                if (_openingReaders![index]) return primary;
                _openingReaders[index] = true;
                BeginOpen();
            }

            SafeFileHandle? created = null;
            try
            {
                try
                {
                    created = File.OpenHandle(Path, FileMode.Open, FileAccess.Read,
                        FileShare.ReadWrite | FileShare.Delete, FileOptions.RandomAccess);
                }
                catch (IOException) { return primary; }
                catch (UnauthorizedAccessException) { return primary; }
                lock (_handleGate)
                {
                    ObjectDisposedException.ThrowIf(_closed, this);
                    Volatile.Write(ref _readers![index], created);
                }
                var result = created;
                created = null;
                return result;
            }
            finally
            {
                created?.Dispose();
                lock (_handleGate)
                {
                    _openingReaders![index] = false;
                    EndOpen();
                }
            }
        }

        private void BeginOpen()
        {
            if (_openingHandles++ == 0) _opensIdle.Reset();
        }

        private void EndOpen()
        {
            if (--_openingHandles == 0) _opensIdle.Set();
        }

        public int ReaderHandleCount
        {
            get
            {
                if (_readers is not { } readers) return 0;
                var count = 0;
                for (var index = 0; index < readers.Length; index++)
                    if (Volatile.Read(ref readers[index]) is not null) count++;
                return count;
            }
        }

        public void Dispose()
        {
            SafeFileHandle? primary;
            lock (_handleGate)
            {
                if (_closed) return;
                _closed = true;
                primary = _openedPrimary;
            }
            // If an open was in flight, its factory observes _closed and closes its own handle.
            // Wait outside every cache/handle lock before deleting the file/session directory.
            _opensIdle.Wait();
            if (_readers is { } readers)
                for (var index = 0; index < readers.Length; index++)
                    Interlocked.Exchange(ref readers[index], null)?.Dispose();
            primary?.Dispose();
            _opensIdle.Dispose();
            GC.SuppressFinalize(this);
        }
    }
}
