namespace UnityAssetExplorer.App.Ui;

/// <summary>
/// A single latest observation, not a queue of GUI callbacks. Report never posts to, locks or
/// waits for the UI; the UI thread drains it at its own display cadence. Retired runs stay inert.
/// </summary>
internal sealed class ProgressMailbox<T>(Comparison<T>? compare = null) : IProgress<T> where T : struct
{
    private Observation? _latest;
    private Observation? _seen;
    private int _retired;

    public void Report(T value)
    {
        var current = Volatile.Read(ref _latest);
        Observation? replacement = null;
        while (Volatile.Read(ref _retired) == 0)
        {
            // Parallel workers can publish an earlier completion after a later one. Keep stage
            // and completed-unit order monotonic without serializing their I/O on a display lock.
            if (current is not null && compare is not null && compare(value, current.Value) < 0) return;
            replacement ??= new(value);
            var observed = Interlocked.CompareExchange(ref _latest, replacement, current);
            if (ReferenceEquals(observed, current)) return;
            current = observed;
        }
    }

    /// <summary>Single UI consumer. An unchanged observation does not trigger repainting.</summary>
    public bool TryRead(out T value)
    {
        var latest = Volatile.Read(ref _latest);
        if (Volatile.Read(ref _retired) != 0 || latest is null || ReferenceEquals(latest, _seen))
        {
            value = default;
            return false;
        }
        _seen = latest;
        value = latest.Value;
        return true;
    }

    public void Retire()
    {
        Interlocked.Exchange(ref _retired, 1);
        Interlocked.Exchange(ref _latest, null);
        _seen = null;
    }

    private sealed record Observation(T Value);
}
