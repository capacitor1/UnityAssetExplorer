using System.Text;

namespace UnityAssetExplorer.Core.Assets.Spine;

/// <summary>
/// Structural parsing for the two Spine payloads once the serialized asset graph has identified
/// them: a skeleton is JSON or Spine's length-prefixed binary format, and an atlas is page
/// headers followed by <c>size:</c>/<c>format:</c> fields. This type never decides which assets
/// are Spine resources; that decision belongs to <see cref="SpineExport"/>'s graph walk.
/// </summary>
public static class SpineTextFormat
{
    public static bool IsJsonSkeleton(ReadOnlySpan<byte> bytes)
    {
        // Inspect the whole payload: a large skeleton JSON routinely puts "bones"/"slots" far
        // beyond any fixed prefix, so truncating here would misclassify a valid JSON skeleton.
        var text = Decode(bytes, int.MaxValue);
        var trimmed = text.AsSpan().TrimStart();
        if (trimmed.Length > 0 && trimmed[0] == '\uFEFF') trimmed = trimmed[1..].TrimStart();
        if (trimmed.Length == 0 || trimmed[0] != '{') return false;
        return text.Contains("\"skeleton\"", StringComparison.Ordinal) &&
               (text.Contains("\"bones\"", StringComparison.Ordinal) ||
                text.Contains("\"slots\"", StringComparison.Ordinal));
    }

    public static bool IsAtlasText(ReadOnlySpan<byte> bytes)
    {
        // Atlas metadata can follow very large region tables; truncating would miss size/format.
        var text = Decode(bytes, int.MaxValue);
        var hasSize = false;
        var hasFormat = false;
        var hasFilter = false;
        var hasRepeat = false;
        var pageCount = 0;
        var lines = SplitLines(text);
        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i].Trim();
            if (line.Length == 0) continue;
            if (line.StartsWith("size:", StringComparison.OrdinalIgnoreCase)) hasSize = true;
            else if (line.StartsWith("format:", StringComparison.OrdinalIgnoreCase)) hasFormat = true;
            else if (line.StartsWith("filter:", StringComparison.OrdinalIgnoreCase)) hasFilter = true;
            else if (line.StartsWith("repeat:", StringComparison.OrdinalIgnoreCase)) hasRepeat = true;
            if (i + 1 < lines.Count && IsPageHeader(line) && StartsWithSize(lines[i + 1]))
            {
                pageCount++;
            }
        }

        return hasSize && (hasFormat || hasFilter || hasRepeat) && pageCount > 0;
    }

    public static bool IsBinarySkeleton(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < 4) return false;
        var start = bytes[0] == 0xEF && bytes.Length >= 3 && bytes[1] == 0xBB && bytes[2] == 0xBF ? 3 : 0;

        // Some Spine exporters store the hash as a fixed 64-bit/32-bit value followed by the
        // same length-prefixed version string.
        foreach (var skip in new[] { 8, 4 })
        {
            var versionStart = start + skip;
            if (versionStart >= bytes.Length) continue;
            if (TryVersionAt(bytes, versionStart)) return true;
        }

        // Spine binary files normally start with a hash string followed by the version string.
        // Some exporters omit the hash; accept a leading version string as a second documented
        // shape, still requiring the full varint-string/version structure.
        var position = start;
        if (!TryReadVarint(bytes, ref position, out var firstCount) || firstCount <= 1 ||
            firstCount > 129)
        {
            return false;
        }

        var firstLength = firstCount - 1; // Spine strings store count = byteCount + 1.
        if (position + firstLength > bytes.Length) return false;
        var first = bytes.Slice(position, firstLength);
        position += firstLength;
        if (IsVersionString(first)) return true;
        if (!IsPrintableAscii(first)) return false;
        return TryVersionAt(bytes, position);
    }

    private static bool TryVersionAt(ReadOnlySpan<byte> bytes, int start)
    {
        var position = start;
        if (!TryReadVarint(bytes, ref position, out var count) || count <= 3 || count > 33)
        {
            return false;
        }

        var length = count - 1;
        if (position + length > bytes.Length) return false;
        return IsVersionString(bytes.Slice(position, length));
    }

    private static bool IsVersionString(ReadOnlySpan<byte> version)
    {
        if (version.Length < 3 || version[0] < (byte)'0' || version[0] > (byte)'9') return false;
        var hasDot = false;
        foreach (var value in version)
        {
            if (value == (byte)'.') hasDot = true;
            else if (value < (byte)'0' || value > (byte)'9') return false;
        }

        return hasDot;
    }

    /// <summary>
    /// Page image names in an atlas, preserving relative directories such as
    /// <c>png/main_character.png</c>. Region lines are deliberately ignored.
    /// </summary>
    public static IReadOnlyList<string> ReadAtlasPageNames(ReadOnlySpan<byte> bytes)
    {
        var text = Decode(bytes, int.MaxValue);
        var lines = SplitLines(text);
        var pages = new List<string>();
        for (var i = 0; i + 1 < lines.Count; i++)
        {
            var line = lines[i].Trim();
            if (line.Length == 0 || !IsPageHeader(line)) continue;
            if (StartsWithSize(lines[i + 1])) pages.Add(line);
        }

        return pages;
    }

    private static bool IsPageHeader(string line)
        => !line.Contains(':') && !line.Contains('\t') && !line.StartsWith('#');

    private static bool StartsWithSize(string line)
        => line.Trim().StartsWith("size:", StringComparison.OrdinalIgnoreCase);

    private static bool TryReadVarint(ReadOnlySpan<byte> bytes, ref int position, out int value)
    {
        ulong result = 0;
        var shift = 0;
        for (var i = 0; i < 5 && position < bytes.Length; i++)
        {
            var current = bytes[position++];
            result |= (ulong)(current & 0x7F) << shift;
            if ((current & 0x80) == 0)
            {
                if (result > int.MaxValue)
                {
                    value = 0;
                    return false;
                }

                value = (int)result;
                return true;
            }

            shift += 7;
        }

        value = 0;
        return false;
    }

    private static bool IsPrintableAscii(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length == 0) return false;
        foreach (var value in bytes)
        {
            if (value < 0x20 || value > 0x7E) return false;
        }

        return true;
    }

    private static string Decode(ReadOnlySpan<byte> bytes, int maxBytes)
    {
        var length = Math.Min(bytes.Length, maxBytes);
        return Encoding.UTF8.GetString(bytes[..length]);
    }

    private static List<string> SplitLines(string text)
    {
        var normalized = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        return [.. normalized.Split('\n')];
    }
}
