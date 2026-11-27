using System.Text.Json;

namespace UnityAssetExplorer.Core.IO;

/// <summary>Streams JSON string values in .NET 10 segments without imposing a value-size quota.</summary>
internal static class JsonStreamWriter
{
    public static void WriteString(Utf8JsonWriter writer, string? name, string value,
        CancellationToken cancellationToken = default)
    {
        if (name is not null) writer.WritePropertyName(name);
        var remaining = value.AsSpan();
        do
        {
            cancellationToken.ThrowIfCancellationRequested();
            var count = Math.Min(remaining.Length, 4096);
            var final = count == remaining.Length;
            writer.WriteStringValueSegment(remaining[..count], final);
            remaining = remaining[count..];
            if (!final) writer.Flush();
        } while (!remaining.IsEmpty);
    }
}
