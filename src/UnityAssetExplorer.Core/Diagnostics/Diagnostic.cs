namespace UnityAssetExplorer.Core.Diagnostics;

public enum DiagnosticSeverity
{
    Info,
    Warning,
    Error,
}

/// <summary>
/// A timestamped, non-fatal finding. The full exception (when present) and a readable message are
/// the evidence; there are no custom error-code categories.
/// </summary>
public sealed record Diagnostic(
    DiagnosticSeverity Severity,
    string Message,
    string? File = null,
    long Offset = -1,
    long? ObjectPathId = null,
    Exception? Exception = null)
{
    /// <summary>
    /// Exact capture instant. Created from <paramref name="timeProvider"/> (or
    /// <see cref="TimeProvider.System"/>) by <see cref="DiagnosticBag"/>, so tests can inject a fake
    /// clock. Stored as a <see cref="DateTimeOffset"/>; <see cref="ToString"/> renders it in local time.
    /// </summary>
    public DateTimeOffset Timestamp { get; init; } = TimeProvider.System.GetUtcNow();

    /// <summary>
    /// The capture thread, so a diagnostic written by a parallel load/export branch can be traced
    /// back to that branch instead of reading as an interleaved flat log.
    /// </summary>
    public int ThreadId { get; init; } = Environment.CurrentManagedThreadId;

    /// <summary>
    /// Monotonic sequence on the owning <see cref="DiagnosticBag"/> timeline, shared with trace
    /// events. Assigned by the bag; a negative value means the diagnostic was built outside a bag.
    /// </summary>
    public long Sequence { get; init; } = -1;

    /// <summary>
    /// How many times an identical finding was folded into this one by <see cref="DiagnosticBag"/>.
    /// A batch failure that repeats once per object therefore shows a count instead of one entry
    /// per object, without dropping the evidence.
    /// </summary>
    public int RepeatCount { get; init; } = 1;

    public string DetailText
    {
        get
        {
            var text = Exception is null ? Message : Message + Environment.NewLine + Exception;
            return RepeatCount > 1 ? $"{text} (repeated {RepeatCount} times)" : text;
        }
    }

    /// <summary>
    /// Identity of the finding, ignoring timestamp, thread, sequence and repeat count.
    /// <see cref="DiagnosticBag"/> folds findings that share it. Kept internal: a public method on a
    /// record would add another public-equality component.
    /// </summary>
    internal static bool SameFinding(Diagnostic left, Diagnostic right) =>
        left.Severity == right.Severity &&
        string.Equals(left.Message, right.Message, StringComparison.Ordinal) &&
        string.Equals(left.File, right.File, StringComparison.Ordinal) &&
        left.Offset == right.Offset &&
        left.ObjectPathId == right.ObjectPathId;

    public override string ToString()
    {
        var timestamp = Timestamp.ToLocalTime();
        var location = Offset >= 0 ? $"{File ?? "<unknown>"}@0x{Offset:X}" : File;
        var body = DetailText;
        return location is null
            ? $"[{timestamp:yyyy-MM-dd HH:mm:ss.fff}][{Severity}] {body}"
            : $"[{timestamp:yyyy-MM-dd HH:mm:ss.fff}][{Severity}] {location}: {body}";
    }
}
