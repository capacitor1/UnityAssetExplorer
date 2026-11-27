using System.Text.Json;
using System.Text.Json.Serialization;

namespace UnityAssetExplorer.Core.Diagnostics;

internal sealed record DiagnosticExportFile(
    string Format,
    int Version,
    DateTimeOffset ExportedAt,
    IReadOnlyList<DiagnosticExportEntry> Diagnostics,
    IReadOnlyList<TraceExportEntry> Trace);

/// <summary>
/// Machine-readable diagnostic evidence: message + full exception type/message/stack trace plus
/// the trace timeline around the same session. Never contains asset bytes or key material.
/// </summary>
internal sealed record DiagnosticExportEntry(
    long Sequence,
    DateTimeOffset Timestamp,
    string Severity,
    string Message,
    string? File,
    long? Offset,
    long? ObjectPathId,
    int ThreadId,
    int RepeatCount,
    ExceptionExportEntry? Exception);

internal sealed record ExceptionExportEntry(
    string Type,
    string Message,
    string? InternalType,
    string? InternalMessage,
    string? StackTrace);

internal sealed record TraceExportEntry(
    long Sequence,
    DateTimeOffset Timestamp,
    int ThreadId,
    string Operation,
    string Source,
    long InputLength,
    long OutputLength,
    long? Offset,
    string? Detail);

[JsonSourceGenerationOptions(
    WriteIndented = true,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(DiagnosticExportFile))]
internal sealed partial class DiagnosticExportJsonContext : JsonSerializerContext;

/// <summary>
/// Writes diagnostics as machine-readable JSON for a bug report: one array of findings and one
/// trace timeline, both carrying the shared sequence number so a reader can interleave them.
/// Never contains asset bytes or key material; exceptions are written as type + message + stack.
/// </summary>
public static class DiagnosticReport
{
    public const string FormatName = "unity-asset-explorer.diagnostics";
    public const int FormatVersion = 1;

    /// <summary>
    /// Serializes <paramref name="diagnostics"/> and optional <paramref name="trace"/> to JSON. A
    /// trace that was not captured is written as an empty array. Null entries are rejected.
    /// </summary>
    public static void WriteJson(Stream destination, IReadOnlyList<Diagnostic> diagnostics,
        IReadOnlyCollection<TraceEvent>? trace = null, DateTimeOffset? exportedAt = null)
    {
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentNullException.ThrowIfNull(diagnostics);

        var file = new DiagnosticExportFile(
            FormatName,
            FormatVersion,
            exportedAt ?? DateTimeOffset.UtcNow,
            ToEntries(diagnostics),
            ToEntries(trace));
        JsonSerializer.Serialize(destination, file, DiagnosticExportJsonContext.Default.DiagnosticExportFile);
        destination.Flush();
    }

    /// <summary>
    /// Convenience overload that writes the file atomically through a sibling temp file, so a failed
    /// export never leaves a truncated report that looks valid.
    /// </summary>
    public static void WriteJsonFile(string path, IReadOnlyList<Diagnostic> diagnostics,
        IReadOnlyCollection<TraceEvent>? trace = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = File.Create(temporary))
                WriteJson(stream, diagnostics, trace);
            File.Move(temporary, path, overwrite: true);
        }
        catch
        {
            // Best-effort cleanup must never replace the reason the write failed.
            try { File.Delete(temporary); } catch (Exception) { }
            throw;
        }
    }

    private static List<DiagnosticExportEntry> ToEntries(IReadOnlyList<Diagnostic> diagnostics)
    {
        var entries = new List<DiagnosticExportEntry>(diagnostics.Count);
        foreach (var diagnostic in diagnostics)
        {
            ArgumentNullException.ThrowIfNull(diagnostic);
            entries.Add(new DiagnosticExportEntry(
                diagnostic.Sequence,
                diagnostic.Timestamp,
                diagnostic.Severity.ToString(),
                diagnostic.Message,
                diagnostic.File,
                diagnostic.Offset >= 0 ? diagnostic.Offset : null,
                diagnostic.ObjectPathId,
                diagnostic.ThreadId,
                diagnostic.RepeatCount,
                ToEntry(diagnostic.Exception)));
        }

        return entries;
    }

    private static List<TraceExportEntry> ToEntries(IReadOnlyCollection<TraceEvent>? trace)
    {
        if (trace is null || trace.Count == 0) return [];

        var entries = new List<TraceExportEntry>(trace.Count);
        foreach (var item in trace)
        {
            ArgumentNullException.ThrowIfNull(item);
            entries.Add(new TraceExportEntry(
                item.Sequence,
                item.Timestamp,
                item.ThreadId,
                item.Operation,
                item.Source,
                item.InputLength,
                item.OutputLength,
                item.Offset >= 0 ? item.Offset : null,
                item.Detail));
        }

        return entries;
    }

    /// <summary>
    /// Returns every diagnostic and trace event from the given bags merged by sequence. A
    /// diagnostic created outside a bag has no sequence; it sorts after every sequenced item so it
    /// is never lost between two pipeline operations.
    /// </summary>
    public static TimelineEntry[] MergeTimeline(params DiagnosticBag?[] bags)
    {
        ArgumentNullException.ThrowIfNull(bags);
        var entries = new List<TimelineEntry>();
        foreach (var bag in bags)
        {
            if (bag is null) continue;
            foreach (var diagnostic in bag.Snapshot())
                entries.Add(new TimelineEntry(diagnostic.Sequence, diagnostic.Timestamp, diagnostic, null));
            foreach (var trace in bag.Trace)
                entries.Add(new TimelineEntry(trace.Sequence, trace.Timestamp, null, trace));
        }

        entries.Sort(static (left, right) =>
        {
            var bySequence = left.Sequence.CompareTo(right.Sequence);
            return bySequence != 0 ? bySequence : left.Timestamp.CompareTo(right.Timestamp);
        });
        return [.. entries];
    }

    /// <summary>One row of the merged timeline; exactly one of the two payloads is set.</summary>
    public readonly record struct TimelineEntry(
        long Sequence, DateTimeOffset Timestamp, Diagnostic? Diagnostic, TraceEvent? Trace);

    private static ExceptionExportEntry? ToEntry(Exception? exception)
    {
        if (exception is null) return null;
        var inner = exception.InnerException;
        return new ExceptionExportEntry(
            exception.GetType().FullName ?? exception.GetType().Name,
            exception.Message,
            inner?.GetType().FullName,
            inner?.Message,
            exception.StackTrace?.Replace("\r\n", "\n", StringComparison.Ordinal));
    }
}
