using System.Buffers;
using System.Text.Encodings.Web;
using System.Text.Json;
using UnityAssetExplorer.Core.Diagnostics;
using UnityAssetExplorer.Core.IO;

namespace UnityAssetExplorer.Core.Games.Hoyoverse.Assets;

/// <summary>Streaming object/array JSON formatting without constructing a payload DOM or guessing binary text.</summary>
internal static class PayloadJsonWriter
{
    private static ReadOnlySpan<byte> Utf8Bom => [0xEF, 0xBB, 0xBF];

    // Streaming windows start small and grow on demand; this is one initial read size, not a quota.
    private const int StreamingWindow = 8 << 10;

    internal static bool LooksComposite(IRandomAccessSource source, CancellationToken ct)
    {
        var buffer = new byte[(int)Math.Min(4096, source.Length)];
        long offset = 0;
        while (offset < source.Length)
        {
            ct.ThrowIfCancellationRequested();
            var count = (int)Math.Min(buffer.Length, source.Length - offset);
            source.ReadExactly(offset, buffer.AsSpan(0, count));
            var start = offset == 0 && count >= Utf8Bom.Length && buffer.AsSpan(0, Utf8Bom.Length).SequenceEqual(Utf8Bom)
                ? Utf8Bom.Length
                : 0;
            for (var i = start; i < count; i++)
                if (buffer[i] is not (9 or 10 or 13 or 32)) return buffer[i] is (byte)'{' or (byte)'[';
            offset += count;
        }
        return false;
    }

    internal static void Write(IRandomAccessSource source, string path, CancellationToken ct)
    {
        using var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16);
        Write(source, stream, ct);
    }

    internal static void Write(IRandomAccessSource source, Stream stream, CancellationToken ct)
    {
        using var writer = new Utf8JsonWriter(stream, Options());
        var state = new JsonReaderState(new() { MaxDepth = int.MaxValue });
        var initial = (int)Math.Min(StreamingWindow, (long)Math.Max(source.Length, 1));
        var buffer = ArrayPool<byte>.Shared.Rent(initial);
        try
        {
            long offset = 0; var buffered = 0; var first = true;
            if (source.Length >= Utf8Bom.Length)
            {
                Span<byte> bom = stackalloc byte[3]; source.ReadExactly(0, bom);
                if (bom.SequenceEqual(Utf8Bom)) offset = Utf8Bom.Length;
            }
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                var count = (int)Math.Min(buffer.Length - buffered, source.Length - offset);
                source.ReadExactly(offset, buffer.AsSpan(buffered, count)); offset += count; buffered += count;
                var final = offset == source.Length;
                var reader = new Utf8JsonReader(buffer.AsSpan(0, buffered), final, state);
                var tokens = 0;
                while (reader.Read())
                {
                    if ((tokens++ & 1023) == 0) ct.ThrowIfCancellationRequested();
                    if (first && reader.TokenType is not (JsonTokenType.StartArray or JsonTokenType.StartObject))
                        throw new JsonException("MiHoYoBinData JSON root must be an object or array.");
                    first = false;
                    WriteToken(writer, ref reader);
                }
                var consumed = (int)reader.BytesConsumed;
                state = reader.CurrentState;
                buffered -= consumed; buffer.AsSpan(consumed, buffered).CopyTo(buffer);
                if (final)
                {
                    if (first || buffered != 0 || reader.CurrentDepth != 0) throw new JsonException("Incomplete JSON payload.");
                    writer.Flush(); return;
                }
                if (buffered == buffer.Length)
                {
                    if (buffer.Length == Array.MaxLength)
                        throw new SystemCapacityException("JSON token exceeds the CLR input buffer capacity.");
                    // Grow only when one token does not fit the window; the previous rented page is
                    // returned before the larger one is used.
                    var next = (int)Math.Min(Array.MaxLength, (long)buffer.Length * 2);
                    var larger = ArrayPool<byte>.Shared.Rent(next);
                    buffer.AsSpan(0, buffered).CopyTo(larger);
                    ArrayPool<byte>.Shared.Return(buffer);
                    buffer = larger;
                }
                writer.Flush(); // I/O policy only; no data/token/depth quota.
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer, clearArray: false);
        }
    }

    private static void WriteToken(Utf8JsonWriter writer, ref Utf8JsonReader reader)
    {
        switch (reader.TokenType)
        {
            case JsonTokenType.StartObject: writer.WriteStartObject(); break;
            case JsonTokenType.EndObject: writer.WriteEndObject(); break;
            case JsonTokenType.StartArray: writer.WriteStartArray(); break;
            case JsonTokenType.EndArray: writer.WriteEndArray(); break;
            case JsonTokenType.PropertyName: writer.WritePropertyName(reader.GetString()!); break;
            case JsonTokenType.String: writer.WriteStringValue(reader.GetString()); break;
            case JsonTokenType.Number: writer.WriteRawValue(reader.ValueSpan, skipInputValidation: true); break;
            case JsonTokenType.True: writer.WriteBooleanValue(true); break;
            case JsonTokenType.False: writer.WriteBooleanValue(false); break;
            case JsonTokenType.Null: writer.WriteNullValue(); break;
            default: throw new JsonException("Unsupported JSON token.");
        }
    }

    private static JsonWriterOptions Options() => new()
    {
        Indented = true,
        MaxDepth = int.MaxValue,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };
}

