namespace UnityAssetExplorer.Core.Export;

/// <summary>
/// Orders publication inside one collision group, not across the entire batch. Decoding, writing
/// and hashing stay parallel; skipped/failed requests always advance their group's sequence.
/// </summary>
internal sealed class ExportCommitOrder(int count)
{
    // Monitor's condition variable must use an object monitor, not System.Threading.Lock.
    private readonly object _gate = new();
    private readonly bool[] _completed = new bool[count];
    private int _next;

    public void WaitForTurn(int index, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            if (index == _next)
            {
                return;
            }
        }

        using var registration = cancellationToken.Register(
            static state => ((ExportCommitOrder)state!).WakeWaiters(), this);
        lock (_gate)
        {
            while (index > _next)
            {
                cancellationToken.ThrowIfCancellationRequested();
                Monitor.Wait(_gate);
            }

            cancellationToken.ThrowIfCancellationRequested();
        }
    }

    public void Complete(int index)
    {
        lock (_gate)
        {
            _completed[index] = true;
            while (_next < _completed.Length && _completed[_next])
            {
                _next++;
            }

            Monitor.PulseAll(_gate);
        }
    }

    private void WakeWaiters()
    {
        lock (_gate)
        {
            Monitor.PulseAll(_gate);
        }
    }
}
