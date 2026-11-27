using System.Globalization;

namespace UnityAssetExplorer.Core.Assets.Common;

/// <summary>Unity version tuple (<c>5.6.5f1</c>, <c>2019.4.40f1</c>, <c>6000.0.23f1</c>).</summary>
internal readonly record struct UnityVersion(int Major, int Minor, int Patch, char ReleaseType = '\0', int ReleaseNumber = 0)
{
    /// <summary>Fallback for layouts that predate the 2017 version scheme.</summary>
    public static UnityVersion Legacy4 { get; } = new(4, 0, 0);

    public bool AtLeast(int major, int minor = 0)
        => Major > major || (Major == major && Minor >= minor);

    public static UnityVersion Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        // Parse over a span: no Split array, no char[] for the digit prefix, no substring per part.
        ReadOnlySpan<char> span = text;
        var major = ParsePart(ref span, '.', 5);
        var minor = ParsePart(ref span, '.', 0);
        var patchPart = span;   // the remainder after the second dot is "<digits><release><number>"
        var thirdDot = patchPart.IndexOf('.');
        if (thirdDot >= 0) patchPart = patchPart[..thirdDot];
        var digits = 0;
        while (digits < patchPart.Length && char.IsAsciiDigit(patchPart[digits])) digits++;
        var patch = int.TryParse(patchPart[..digits], NumberStyles.Integer, CultureInfo.InvariantCulture, out var p) ? p : 0;
        var releaseType = digits < patchPart.Length ? patchPart[digits] : '\0';
        var releaseNumber = digits + 1 < patchPart.Length &&
            int.TryParse(patchPart[(digits + 1)..], NumberStyles.Integer, CultureInfo.InvariantCulture, out var number)
            ? number : 0;
        return new UnityVersion(major, minor, patch, releaseType, releaseNumber);
    }

    /// <summary>Reads one dot-separated numeric part and advances past the separator.</summary>
    private static int ParsePart(ref ReadOnlySpan<char> span, char separator, int fallback)
    {
        var end = span.IndexOf(separator);
        var part = end < 0 ? span : span[..end];
        span = end < 0 ? ReadOnlySpan<char>.Empty : span[(end + 1)..];
        return int.TryParse(part, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
            ? value
            : fallback;
    }
}
