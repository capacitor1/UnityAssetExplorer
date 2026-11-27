namespace UnityAssetExplorer.Core.Session;

/// <summary>
/// Serializes observer calls independently of session/source/cache locks. A host should post state
/// to a nonblocking mailbox rather than synchronously waiting for a GUI thread from Report.
/// </summary>
internal sealed class AssetLoadProgressReporter
{
    private readonly Lock _gate = new();
    private long _sequence;

    public Phase Begin(IProgress<AssetLoadProgress>? observer, AssetLoadStage stage, int total, string phaseName)
    {
        var phase = new Phase(this, observer, stage, total, phaseName);
        phase.Start(null);
        return phase;
    }

    internal sealed class Phase(AssetLoadProgressReporter owner, IProgress<AssetLoadProgress>? observer,
        AssetLoadStage stage, int total, string phaseName)
    {
        private int _completed;
        private string? _lastItem;
        private Exception? _observerFailure;

        /// <summary>First failure raised by the host observer; observing never fails a load.</summary>
        public Exception? ObserverFailure => _observerFailure;

        public void Start(string? item)
        {
            if (observer is null) return;
            AssetLoadProgress progress;
            lock (owner._gate)
            {
                _lastItem = item;
                progress = Snapshot();
            }
            Observe(progress);
        }

        public void Complete(string? item)
        {
            if (observer is null) return;
            AssetLoadProgress? progress = null;
            lock (owner._gate)
            {
                _lastItem = item;
                _completed++;
                // The final observation follows stable merging/publication, not merely the
                // final worker finishing its private preparation.
                if (_completed < total) progress = Snapshot();
            }
            if (progress is { } value) Observe(value);
        }

        public void Finish()
        {
            if (observer is null) return;
            AssetLoadProgress progress;
            lock (owner._gate)
            {
                if (_completed != total)
                    throw new InvalidOperationException("The progress phase has unfinished work items.");
                progress = Snapshot();
            }
            Observe(progress);
        }

        private AssetLoadProgress Snapshot()
            => new(stage, _completed, total, _lastItem)
            {
                PhaseName = phaseName,
                Sequence = checked(++owner._sequence),
            };

        private void Observe(AssetLoadProgress progress)
        {
            try
            {
                observer!.Report(progress);
            }
            catch (Exception ex)
            {
                // Progress is diagnostic only. A broken host observer must not abort or skew a
                // load; the first failure stays inspectable instead of escaping the pipeline.
                Interlocked.CompareExchange(ref _observerFailure, ex, null);
            }
        }
    }
}
