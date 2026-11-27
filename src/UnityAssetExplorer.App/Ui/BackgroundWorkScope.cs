namespace UnityAssetExplorer.App.Ui;

/// <summary>
/// Tracks actual worker completion, not UI continuations. Retirement cancels and drains before
/// disposing sources; it never waits on the UI thread or polls for task completion.
/// </summary>
internal sealed class BackgroundWorkScope : IAsyncDisposable
{
    private readonly Lock _gate = new();
    private readonly CancellationTokenSource _lifetime = new();
    private TaskCompletionSource _idle = Completed();
    private int _active;
    private bool _retired;
    private bool _lifetimeDisposed;
    private Task? _disposeTask;
    private static TaskCompletionSource Completed()
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        completion.SetResult();
        return completion;
    }
    public Task<T> Run<T>(Func<CancellationToken, T> work, CancellationToken cancellationToken = default)
    {
        CancellationTokenSource linked;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_retired, this);
            linked = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token, cancellationToken);
            if (_active++ == 0) _idle = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }
        // Do not pass the token to Task.Run: its finally must execute even when canceled before scheduling.
        return Task.Run(() =>
        {
            try { linked.Token.ThrowIfCancellationRequested(); return work(linked.Token); }
            finally
            {
                linked.Dispose();
                lock (_gate) if (--_active == 0) _idle.TrySetResult();
            }
        });
    }
    public Task WhenIdleAsync() { lock (_gate) return _idle.Task; }

    public ValueTask DisposeAsync()
    {
        Task idle;
        TaskCompletionSource completion;
        lock (_gate)
        {
            if (_disposeTask is not null) return new(_disposeTask);
            if (_lifetimeDisposed) return ValueTask.CompletedTask;
            _retired = true;
            idle = _idle.Task;
            completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
            _disposeTask = completion.Task;
        }
        // Cancellation callbacks are external code: never invoke them under the tracking lock.
        _lifetime.Cancel();
        _ = FinishDisposeAsync(idle, completion);
        return new(completion.Task);
    }

    private async Task FinishDisposeAsync(Task idle, TaskCompletionSource completion)
    {
        try
        {
            await idle.ConfigureAwait(false);
            _lifetime.Dispose();
            lock (_gate) _lifetimeDisposed = true;
            completion.TrySetResult();
        }
        catch (Exception ex) { completion.TrySetException(ex); }
    }
}
