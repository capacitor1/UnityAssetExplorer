namespace UnityAssetExplorer.Core.Diagnostics;

/// <summary>
/// A thread-safe collection of diagnostics produced while opening or exporting an asset.
/// Repeated findings with the same message, file, offset and object are folded into one entry and
/// counted, so a failure that repeats per object stays readable without losing the evidence.
/// The bag also owns the trace timeline: diagnostics and trace events share one monotonic sequence
/// and one clock, which makes a failure directly comparable against the pipeline operations around it.
/// </summary>
public sealed class DiagnosticBag
{
    private readonly Lock _gate = new();
    private readonly List<Diagnostic> _items = [];
    private readonly List<TraceEvent> _trace = [];
    private readonly Dictionary<FindingKey, int> _repeats = [];
    private readonly TimeProvider _time;
    private int _errorCount;
    private long _nextSequence;

    public DiagnosticBag() : this(TimeProvider.System) { }

    /// <summary>Injects the clock used for timestamps, so batch timing and ordering are testable.</summary>
    public DiagnosticBag(TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);
        _time = timeProvider;
    }

    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _items.Count;
            }
        }
    }

    public bool HasErrors => Volatile.Read(ref _errorCount) > 0;

    /// <summary>Diagnostics and trace events share this sequence, so a merged timeline is ordered.</summary>
    public long NextSequence => Interlocked.Read(ref _nextSequence);

    /// <summary>Trace timeline, in insertion order. Empty until a container pipeline reports events.</summary>
    public IReadOnlyList<TraceEvent> Trace
    {
        get
        {
            lock (_gate)
            {
                return _trace.ToArray();
            }
        }
    }

    public void Add(Diagnostic diagnostic)
    {
        ArgumentNullException.ThrowIfNull(diagnostic);
        lock (_gate)
        {
            var key = new FindingKey(diagnostic.Severity, diagnostic.Message, diagnostic.File, diagnostic.Offset,
                diagnostic.ObjectPathId);
            if (_repeats.TryGetValue(key, out var index))
            {
                var previous = _items[index];
                // Saturating count: an overflow to a negative number would corrupt the display.
                _items[index] = previous with
                {
                    RepeatCount = SaturatingAdd(previous.RepeatCount, diagnostic.RepeatCount),
                };
                return;
            }

            _repeats.Add(key, _items.Count);
            _items.Add(diagnostic with
            {
                Timestamp = _time.GetUtcNow(),
                Sequence = Interlocked.Increment(ref _nextSequence),
            });
            if (diagnostic.Severity == DiagnosticSeverity.Error)
            {
                Volatile.Write(ref _errorCount, _errorCount + 1);
            }
        }
    }

    /// <summary>
    /// Records one pipeline operation on the shared timeline. Sequence, timestamp and thread are
    /// assigned here, so producers outside this folder do not create events without them.
    /// </summary>
    public void AddTrace(TraceEvent traceEvent)
    {
        ArgumentNullException.ThrowIfNull(traceEvent);
        var stamped = traceEvent with
        {
            Timestamp = _time.GetUtcNow(),
            ThreadId = Environment.CurrentManagedThreadId,
            Sequence = Interlocked.Increment(ref _nextSequence),
        };
        lock (_gate)
        {
            _trace.Add(stamped);
        }
    }

    public void Info(string message, string? file = null, long offset = -1)
        => Add(new Diagnostic(DiagnosticSeverity.Info, message, file, offset));

    public void Warning(string message, string? file = null, long offset = -1, Exception? exception = null)
        => Add(new Diagnostic(DiagnosticSeverity.Warning, message, file, offset, Exception: exception));

    public void Error(string message, string? file = null, long offset = -1, Exception? exception = null)
        => Add(new Diagnostic(DiagnosticSeverity.Error, message, file, offset, Exception: exception));

    /// <summary>
    /// Copies every finding into <paramref name="destination"/>. Simple overload of
    /// <see cref="Snapshot"/> for callers that merge one bag into another (session load, host
    /// diagnostics) without taking an intermediate array.
    /// </summary>
    public void CopyTo(DiagnosticBag destination)
    {
        ArgumentNullException.ThrowIfNull(destination);
        if (ReferenceEquals(destination, this)) return;
        lock (_gate)
        {
            foreach (var item in _items)
            {
                destination.Add(item);
            }
        }
    }

    /// <summary>
    /// Merges findings and trace of <paramref name="source"/> into this bag. Entries keep their
    /// repeat counts and pipeline metadata; only a missing sequence is assigned on import, so the
    /// originating timeline stays visible.
    /// </summary>
    public void MergeFrom(DiagnosticBag source)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (ReferenceEquals(source, this)) return;

        // Copy under the source gate so a concurrent writer cannot observe a torn list.
        List<Diagnostic> items;
        List<TraceEvent> trace;
        lock (source._gate)
        {
            items = [.. source._items];
            trace = [.. source._trace];
        }

        lock (_gate)
        {
            foreach (var item in items) Add(item);
            foreach (var traceItem in trace)
            {
                // Diagnostics are re-stamped by Add. Trace events keep their timestamp/thread but
                // must use the destination's sequence namespace so the merged timeline is monotonic.
                _trace.Add(traceItem with { Sequence = Interlocked.Increment(ref _nextSequence) });
            }
        }
    }

    public Diagnostic[] Snapshot()
    {
        lock (_gate)
        {
            return [.. _items];
        }
    }

    /// <summary>Diagnostics and trace merged by sequence into one machine-readable JSON report.</summary>
    public void WriteJson(Stream destination)
    {
        Diagnostic[] diagnostics;
        TraceEvent[] trace;
        lock (_gate)
        {
            diagnostics = [.. _items];
            trace = [.. _trace];
        }

        DiagnosticReport.WriteJson(destination, diagnostics, trace);
    }

    public void WriteJsonFile(string path) => DiagnosticReport.WriteJsonFile(path, Snapshot(), Trace);

    public void Clear()
    {
        lock (_gate)
        {
            _items.Clear();
            _trace.Clear();
            _repeats.Clear();
            Volatile.Write(ref _errorCount, 0);
        }
    }

    private static int SaturatingAdd(int left, int right)
        => right > 0 && left > int.MaxValue - right ? int.MaxValue : left + right;

    private readonly record struct FindingKey(
        DiagnosticSeverity Severity, string Message, string? File, long Offset, long? ObjectPathId);
}
