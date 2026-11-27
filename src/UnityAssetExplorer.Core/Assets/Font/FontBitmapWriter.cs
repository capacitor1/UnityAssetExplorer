using System.Text.Encodings.Web;
using System.Text.Json;

namespace UnityAssetExplorer.Core.Assets.Font;

/// <summary>
/// Writes the metrics of a custom bitmap font as JSON beside its atlas PNG. The JSON uses the
/// serialized CharacterInfo facts (code point, normalized UVs, pixel rectangle, advance) so the
/// font can be reconstructed without inventing glyph data.
/// </summary>
internal static class FontBitmapWriter
{
    internal static void WriteJson(string path, FontView font, string? atlasFileName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(font);
        using var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16);
        using var writer = new Utf8JsonWriter(stream, new JsonWriterOptions
        {
            Indented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        });
        writer.WriteStartObject();
        writer.WriteString("name", font.Name);
        writer.WriteString("kind", "bitmap");
        if (atlasFileName is not null) writer.WriteString("atlas", atlasFileName);
        writer.WriteNumber("glyphCount", font.Glyphs.Count);
        writer.WriteStartArray("glyphs");
        foreach (var glyph in font.Glyphs)
        {
            writer.WriteStartObject();
            writer.WriteNumber("index", glyph.Index);
            writer.WriteStartObject("uv");
            writer.WriteNumber("x", glyph.UvX);
            writer.WriteNumber("y", glyph.UvY);
            writer.WriteNumber("width", glyph.UvWidth);
            writer.WriteNumber("height", glyph.UvHeight);
            writer.WriteEndObject();
            writer.WriteStartObject("vert");
            writer.WriteNumber("x", glyph.VertX);
            writer.WriteNumber("y", glyph.VertY);
            writer.WriteNumber("width", glyph.VertWidth);
            writer.WriteNumber("height", glyph.VertHeight);
            writer.WriteEndObject();
            writer.WriteNumber("advance", glyph.Advance);
            writer.WriteBoolean("flipped", glyph.Flipped);
            writer.WriteEndObject();
        }
        writer.WriteEndArray();
        writer.WriteEndObject();
        writer.Flush();
    }
}
