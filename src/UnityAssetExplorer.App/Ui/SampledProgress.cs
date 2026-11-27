namespace UnityAssetExplorer.App.Ui;

/// <summary>
/// Worker reports replace one mailbox observation. A UI-owned timer samples it without posting
/// a callback per asset. Construct and dispose on the UI thread; retired runs cannot repaint.
/// </summary>
internal sealed class SampledProgress<T> : IProgress<T>, IDisposable where T : struct
{
    private readonly ProgressMailbox<T> _mailbox;
    private readonly System.Windows.Forms.Timer _timer;
    private readonly Action<T> _update;
    private bool _disposed;

    public SampledProgress(Action<T> update, Comparison<T>? compare = null)
    {
        ArgumentNullException.ThrowIfNull(update);
        _update = update;
        _mailbox = new(compare);
        _timer = new() { Interval = 50 };
        _timer.Tick += (_, _) =>
        {
            if (_mailbox.TryRead(out var value)) _update(value);
        };
        _timer.Start();
    }

    public void Report(T value) => _mailbox.Report(value);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _timer.Stop();
        _mailbox.Retire();
        _timer.Dispose();
    }
}
