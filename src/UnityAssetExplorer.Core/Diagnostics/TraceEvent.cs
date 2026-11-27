using System.Diagnostics;

namespace UnityAssetExplorer.Core.Diagnostics;

/// <summary>
/// One ordered pipeline operation; metadata only, never asset bytes or secret key material.
/// <paramref name="Offset"/> uses <c>-1</c> for "no file offset" so a genuine offset of 0 stays
/// distinguishable, matching <see cref="Diagnostic.Offset"/>.
/// </summary>
public sealed record TraceEvent(string Operation, string Source, long InputLength, long OutputLength,
    long Offset = -1, string? Detail = null)
{
    /// <summary>
    /// Wall-clock instant of the operation. Stamped by <see cref="DiagnosticBag.Trace"/> when the
    /// event is queued; events created through the positional constructor carry their own value.
    /// </summary>
    public DateTimeOffset Timestamp { get; init; } = TimeProvider.System.GetUtcNow();

    /// <summary>Capture thread, matching <see cref="Diagnostic.ThreadId"/> for the same timeline.</summary>
    public int ThreadId { get; init; } = Environment.CurrentManagedThreadId;

    /// <summary>
    /// Monotonic sequence inside the bag timeline. Set by <see cref="DiagnosticBag.Trace"/>; a
    /// negative value means the event never went through the timeline.
    /// </summary>
    public long Sequence { get; init; } = -1;

    public override string ToString() =>
        $"#{Sequence} [{Timestamp.ToLocalTime():yyyy-MM-dd HH:mm:ss.fff}][T{ThreadId}] {Operation} {Source} " +
        $"{InputLength} -> {OutputLength}{FormatOffset()}{FormatDetail()}";

    private string FormatOffset() => Offset >= 0 ? $" @0x{Offset:X}" : string.Empty;

    private string FormatDetail() => string.IsNullOrEmpty(Detail) ? string.Empty : " " + Detail;
}
