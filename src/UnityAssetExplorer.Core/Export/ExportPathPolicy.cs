using System.Text;

namespace UnityAssetExplorer.Core.Export;

/// <summary>
/// Turns asset names and container paths into portable file paths.
/// The rules are deliberately Windows-shaped (invalid characters, reserved device names,
/// trailing dots/spaces) even though Core itself is cross-platform, so an export made on one OS
/// stays readable on another.
/// </summary>
public static class ExportPathPolicy
{
    /// <summary>Characters Windows rejects in a file name, plus control characters.</summary>
    private static readonly char[] InvalidNameChars = ['<', '>', ':', '"', '/', '\\', '|', '?', '*'];

    private static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    /// <summary>Sanitizes invalid characters without truncating a legal name based on length.</summary>
    public static string SanitizeSegment(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return "_";
        }

        var builder = new StringBuilder(value.Length);
        foreach (var ch in value)
        {
            builder.Append(ch < 32 || Array.IndexOf(InvalidNameChars, ch) >= 0 ? '_' : ch);
        }

        var text = builder.ToString().Trim().TrimEnd('.', ' ');
        if (text.Length == 0)
        {
            return "_";
        }

        return IsReserved(text) ? "_" + text : text;
    }

    /// <summary>
    /// Sanitizes a container path into a relative directory. Empty, <c>.</c>, <c>..</c> and drive
    /// prefixes are dropped, so the result can never escape the export root.
    /// </summary>
    public static string SanitizeDirectory(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return string.Empty;
        }

        var normalized = path.Replace('\\', '/');
        var segments = normalized.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var sanitized = new List<string>(segments.Length);

        foreach (var segment in segments)
        {
            var value = segment.Trim();
            if (value.Length == 0 || value == "." || value == "..")
            {
                continue;
            }

            // "C:" or "C:name": drop the drive designator.
            if (value.Length >= 2 && value[1] == ':' && char.IsLetter(value[0]))
            {
                value = value[2..];
                if (value.Length == 0)
                {
                    continue;
                }
            }

            sanitized.Add(SanitizeSegment(value));
        }

        return string.Join(Path.DirectorySeparatorChar, sanitized);
    }

    /// <summary>
    /// Returns a relative directory that is not already reserved in this batch and does not exist
    /// on disk yet. The leaf gets <c>(0)</c>, <c>(1)</c>, ... suffixes when needed, so two models
    /// with the same display name never share or overwrite one folder.
    /// </summary>
    public static string UniqueDirectory(string rootDirectory, string relativeDirectory, ISet<string> reserved)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(relativeDirectory);
        ArgumentNullException.ThrowIfNull(reserved);

        var normalized = relativeDirectory.Replace('\\', '/').Trim('/');
        if (normalized.Length == 0)
        {
            throw new ArgumentException("A relative directory cannot be empty.", nameof(relativeDirectory));
        }

        var slash = normalized.LastIndexOf('/');
        var parent = slash < 0 ? string.Empty : normalized[..slash];
        var leaf = slash < 0 ? normalized : normalized[(slash + 1)..];

        for (var index = 0; ; index++)
        {
            var candidateLeaf = index == 0
                ? leaf
                : $"{leaf} ({index.ToString(System.Globalization.CultureInfo.InvariantCulture)})";
            var candidate = parent.Length == 0 ? candidateLeaf : parent + "/" + candidateLeaf;
            var fullPath = Combine(rootDirectory, candidate.Replace('/', Path.DirectorySeparatorChar));
            if (!Directory.Exists(fullPath) && reserved.Add(candidate))
            {
                return candidate;
            }
        }
    }

    /// <summary>
    /// Combines <paramref name="root"/> with a relative path and verifies the result stays inside
    /// the root. Throws <see cref="InvalidDataException"/> on escape attempts.
    /// </summary>
    public static string Combine(string root, string relativePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        ArgumentNullException.ThrowIfNull(relativePath);

        var fullRoot = Path.GetFullPath(root);
        var combined = Path.GetFullPath(Path.Combine(fullRoot, relativePath));
        var prefix = fullRoot.EndsWith(Path.DirectorySeparatorChar)
            ? fullRoot
            : fullRoot + Path.DirectorySeparatorChar;

        if (!combined.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(combined, fullRoot, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException($"Export path '{combined}' escapes the output directory.");
        }

        return combined;
    }

    // A requested "name (0).ext" can occupy a collision suffix of "name.ext". Strip
    // repeated numeric suffixes so both the batch plan and writer use the same conflict family.
    internal static string CollisionKey(string path)
    {
        var stem = Path.GetFileNameWithoutExtension(path);
        if (!stem.EndsWith(')')) return path;
        var originalLength = stem.Length;
        var extension = Path.GetExtension(path);
        while (stem.EndsWith(')'))
        {
            var opening = stem.LastIndexOf(" (", StringComparison.Ordinal);
            if (opening < 0 || opening + 2 == stem.Length - 1) break;
            var numeric = true;
            for (var index = opening + 2; index < stem.Length - 1; index++)
            {
                if (stem[index] is >= '0' and <= '9') continue;
                numeric = false;
                break;
            }
            if (!numeric) break;
            stem = stem[..opening];
        }
        return stem.Length == originalLength ? path :
            Path.Combine(Path.GetDirectoryName(path) ?? string.Empty, stem + extension);
    }

    private static bool IsReserved(string name)
    {
        var dot = name.IndexOf('.');
        var stem = dot < 0 ? name : name[..dot];
        return ReservedNames.Contains(stem);
    }

}
