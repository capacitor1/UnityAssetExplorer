using System.Globalization;
using System.Text;
using UnityAssetExplorer.Core.Diagnostics;
using UnityAssetExplorer.Core.Formats.Detection;

namespace UnityAssetExplorer.Core.Session;

public sealed record InspectFileSummary(
    string Path,
    string? ContainerPath,
    string UnityVersion,
    int TargetPlatform,
    bool TypeTreeEnabled,
    int ObjectCount,
    int ExternalCount,
    int? RawTargetPlatform = null);

public sealed record InspectTypeSummary(int ClassId, string TypeName, int Count);

/// <summary>
/// Container/index level summary. It intentionally contains no decoded asset payloads.
/// </summary>
public sealed record InspectReport(
    IReadOnlyList<InspectFileSummary> Files,
    IReadOnlyList<InspectTypeSummary> Types,
    IReadOnlyList<Diagnostic> Diagnostics,
    string? ProfileId = null,
    IReadOnlyList<TraceEvent>? Trace = null)
{
    public string ToText()
    {
        var builder = new StringBuilder();
        if (ProfileId is not null) builder.Append("Profile: ").AppendLine(ProfileId);
        builder.AppendLine(CultureInfo.InvariantCulture, $"Files: {Files.Count}");

        foreach (var file in Files)
        {
            builder.Append("  ").Append(file.Path);

            builder.AppendLine()
                .Append("    unity=").Append(file.UnityVersion.Replace("\r", "\\r", StringComparison.Ordinal).Replace("\n", "\\n", StringComparison.Ordinal))
                .Append(" target=").Append(file.TargetPlatform)
                .Append(" rawTarget=").Append(file.RawTargetPlatform?.ToString(CultureInfo.InvariantCulture) ?? "unknown")
                .Append(" typeTree=").Append(file.TypeTreeEnabled)
                .Append(" objects=").Append(file.ObjectCount)
                .Append(" externals=").Append(file.ExternalCount)
                .AppendLine();
        }

        builder.AppendLine(CultureInfo.InvariantCulture, $"Object types: {Types.Count}");
        foreach (var type in Types)
        {
            builder.Append("  ").Append(type.TypeName)
                .Append(" (").Append(type.ClassId).Append(") x ")
                .AppendLine(type.Count.ToString(CultureInfo.InvariantCulture));
        }

        builder.AppendLine(CultureInfo.InvariantCulture, $"Diagnostics: {Diagnostics.Count}");
        foreach (var diagnostic in Diagnostics)
        {
            builder.Append("  ").AppendLine(diagnostic.ToString());
        }
        if (Trace is { Count: > 0 })
        {
            builder.AppendLine("Pipeline:");
            foreach (var item in Trace)
                builder.Append("  ").Append(item.Operation).Append(' ').Append(item.Source)
                    .Append(' ').Append(item.InputLength).Append(" -> ").Append(item.OutputLength)
                    .Append(" bytes ").AppendLine(item.Detail);
        }

        return builder.ToString();
    }
}
