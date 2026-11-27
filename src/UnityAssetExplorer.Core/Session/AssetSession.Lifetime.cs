using UnityAssetExplorer.Core.Diagnostics;

namespace UnityAssetExplorer.Core.Session;

public sealed partial class AssetSession
{
    private Operation BeginOperation(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_ownershipGate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_operationRunning)
                throw new InvalidOperationException("A loading/catalog operation is already running. Use OpenFiles or LoadFiles for file parallelism.");
            var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetimeCancellation.Token);
            _operationRunning = true;
            return new Operation(this, linked);
        }
    }

    private void EndOperation()
    {
        IDisposable[]? cleanup;
        lock (_ownershipGate)
        {
            _operationRunning = false;
            cleanup = TakeDisposedResources();
        }
        if (cleanup is not null) ReleaseDisposedResources(cleanup);
    }

    private void ThrowIfOperationCanceled(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        // Dispose marks the state before signaling cancellation outside the ownership lock.
        if (_disposed) throw new OperationCanceledException("The session was disposed during loading.", cancellationToken);
    }

    private void Own(IDisposable owner)
    {
        lock (_ownershipGate)
        {
            if (!_disposed)
            {
                _owned.Add(owner);
                return;
            }
        }
        owner.Dispose();
        throw new ObjectDisposedException(nameof(AssetSession));
    }

    /// <summary>
    /// Cancels active loading without blocking its worker or a progress observer. Resources are
    /// released once that admitted operation drains; an idle session releases them immediately.
    /// </summary>
    public void Dispose()
    {
        lock (_ownershipGate)
        {
            if (_disposed) return;
            _disposed = true;
            Volatile.Write(ref _files, FileSnapshot.Empty);
        }
        try
        {
            _lifetimeCancellation.Cancel();
        }
        finally
        {
            IDisposable[]? cleanup;
            lock (_ownershipGate)
            {
                _disposeCancellationSent = true;
                cleanup = TakeDisposedResources();
            }
            if (cleanup is not null) ReleaseDisposedResources(cleanup);
        }
    }

    /// <summary>Waits asynchronously for the actual admitted worker and resource cleanup.</summary>
    public ValueTask DisposeAsync()
    {
        Dispose();
        return new ValueTask(_disposeCompletion.Task);
    }

    private IDisposable[]? TakeDisposedResources()
    {
        if (!_disposed || !_disposeCancellationSent || _operationRunning || _cleanupStarted) return null;
        _cleanupStarted = true;
        var resources = _owned.ToArray();
        _owned.Clear();
        return resources;
    }

    private void ReleaseDisposedResources(IDisposable[] resources)
    {
        // Each release step is isolated. One failing resource must not strand the cache or the
        // lifetime token, and the completion task is always signalled so DisposeAsync can finish.
        try
        {
            DisposeResources(resources, _diagnostics);
            try { Cache.Dispose(); }
            catch (Exception ex) { RecordCleanupFailure("cache", ex); }
            try { _lifetimeCancellation.Dispose(); }
            catch (Exception ex) { RecordCleanupFailure("lifetime token", ex); }
        }
        finally
        {
            _inputPathsByName.Clear();
            _disposeCompletion.TrySetResult();
        }
    }

    private void RecordCleanupFailure(string step, Exception exception)
        => _diagnostics.Add(new(DiagnosticSeverity.Error,
            $"Releasing the session {step} failed: {exception.Message}", Exception: exception));

    private static void DisposeResources(IDisposable[] resources, DiagnosticBag? diagnostics)
    {
        for (var i = resources.Length - 1; i >= 0; i--)
        {
            try { resources[i].Dispose(); }
            catch (Exception ex)
            {
                // Continuing is the only useful cleanup behavior; a foreign Dispose must not
                // abort the remaining releases. Keep the full exception as evidence when a bag
                // is available.
                diagnostics?.Add(new(DiagnosticSeverity.Error,
                    $"Releasing session resource '{resources[i].GetType().FullName}' failed: {ex.Message}",
                    Exception: ex));
            }
        }
    }

    private sealed class Operation(AssetSession owner, CancellationTokenSource cancellation) : IDisposable
    {
        public CancellationToken Token => cancellation.Token;
        public void Dispose()
        {
            cancellation.Dispose();
            owner.EndOperation();
        }
    }

    private sealed class FileSnapshot
    {
        public static FileSnapshot Empty { get; } = new([]);
        public FileSnapshot(AssetFile[] files)
        {
            Items = files;
            View = Array.AsReadOnly(files);
        }
        public AssetFile[] Items { get; }
        public IReadOnlyList<AssetFile> View { get; }
    }
}
