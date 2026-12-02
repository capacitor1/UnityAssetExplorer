using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace UnityAssetExplorer.I18n;

public static class LanguageFileFormat
{
    public const string Extension = ".ulang";
    public const ushort FormatVersion = 1;
    public static ReadOnlySpan<byte> Magic => "ULNG"u8;
}

public enum LanguageVersionState
{
    Unknown,
    Same,
    LanguageOlder,
    LanguageNewer,
}

public sealed record LanguageInfo(
    Guid Id,
    string DisplayName,
    Version RecommendedVersion,
    Version? ApplicationVersion,
    LanguageVersionState VersionState,
    string FilePath,
    int EntryCount);

/// <summary>
/// Read-only view over one UTF-16LE language file. The complete file stays in one byte buffer;
/// entry values are materialized with a direct <see cref="MemoryMarshal.Cast{TFrom,TTo}(ReadOnlySpan{TFrom})"/>
/// instead of an encoding conversion.
/// </summary>
public sealed class LanguageFile
{
    private readonly byte[] _data;
    private readonly Dictionary<string, Entry> _entries;

    private LanguageFile(byte[] data, LanguageInfo info, Dictionary<string, Entry> entries)
    {
        _data = data;
        Info = info;
        _entries = entries;
    }

    public LanguageInfo Info { get; }
    public int EntryCount => _entries.Count;
    public IReadOnlyCollection<string> Keys => _entries.Keys;

    public static LanguageFile Load(string path, Version? applicationVersion = null)
    {
        var fullPath = Path.GetFullPath(path);
        var data = File.ReadAllBytes(fullPath);
        return Parse(data, fullPath, applicationVersion);
    }

    public static LanguageFile Parse(byte[] data, string filePath, Version? applicationVersion = null)
    {
        var span = data.AsSpan();
        if (span.Length < 6 || !span[..4].SequenceEqual(LanguageFileFormat.Magic))
            throw new InvalidDataException("Not a .ulang file (bad magic).");
        var format = System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(span[4..]);
        if (format != LanguageFileFormat.FormatVersion)
            throw new InvalidDataException($"Unsupported language file format {format}.");
        if (span.Length < 6 + 16 + 16 + 2)
            throw new InvalidDataException("Language file header is truncated.");

        var cursor = 6;
        var id = new Guid(span.Slice(cursor, 16));
        cursor += 16;
        var major = System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(span[cursor..]);
        cursor += 4;
        var minor = System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(span[cursor..]);
        cursor += 4;
        var build = System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(span[cursor..]);
        cursor += 4;
        var revision = System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(span[cursor..]);
        cursor += 4;
        var recommendedVersion = CreateVersion(major, minor, build, revision);

        var nameLength = System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(span[cursor..]);
        cursor += 2;
        ValidateRange(span.Length, cursor, nameLength, "display name");
        if ((nameLength & 1) != 0) throw new InvalidDataException("Display name is not UTF-16LE.");
        var displayName = new string(MemoryMarshal.Cast<byte, char>(span.Slice(cursor, nameLength)));
        cursor += nameLength;

        if (cursor + 4 > span.Length) throw new InvalidDataException("Language entry count is missing.");
        var count = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(span[cursor..]);
        cursor += 4;
        if (count > (uint)((span.Length - cursor) / 4))
            throw new InvalidDataException("Language entry count exceeds the remaining file size.");

        var entries = new Dictionary<string, Entry>((int)Math.Min(count, 4096), StringComparer.Ordinal);
        for (uint i = 0; i < count; i++)
        {
            if (cursor + 2 > span.Length) throw new InvalidDataException("Language key length is truncated.");
            var keyLength = System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(span[cursor..]);
            cursor += 2;
            if (keyLength == 0) throw new InvalidDataException("Language keys cannot be empty.");
            ValidateRange(span.Length, cursor, keyLength, "key");
            var keyBytes = span.Slice(cursor, keyLength);
            for (var index = 0; index < keyBytes.Length; index++)
            {
                if (keyBytes[index] > 0x7F)
                    throw new InvalidDataException("Language keys must be ASCII.");
            }
            var key = Encoding.ASCII.GetString(keyBytes);
            cursor += keyLength;

            if (cursor + 2 > span.Length) throw new InvalidDataException("Language value length is truncated.");
            var valueLength = System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(span[cursor..]);
            cursor += 2;
            ValidateRange(span.Length, cursor, valueLength, "value");
            if ((valueLength & 1) != 0) throw new InvalidDataException("Language values must be UTF-16LE.");
            if (!entries.TryAdd(key, new Entry(cursor, valueLength)))
                throw new InvalidDataException($"Duplicate language key '{key}'.");
            cursor += valueLength;
        }

        var state = CompareVersion(recommendedVersion, applicationVersion);
        var info = new LanguageInfo(id, displayName, recommendedVersion, applicationVersion, state, filePath, entries.Count);
        return new LanguageFile(data, info, entries);
    }

    public bool TryGetValue(string key, out ReadOnlySpan<char> value)
    {
        if (_entries.TryGetValue(key, out var entry))
        {
            value = MemoryMarshal.Cast<byte, char>(_data.AsSpan(entry.Offset, entry.ByteLength));
            return true;
        }
        value = default;
        return false;
    }

    public string GetValue(string key) => TryGetValue(key, out var value) ? new string(value) : string.Empty;

    private static Version CreateVersion(int major, int minor, int build, int revision)
    {
        if (major < 0 || minor < 0)
            throw new InvalidDataException("Language recommended version has a negative major or minor component.");
        if (build < 0) return new Version(major, minor);
        if (revision < 0) return new Version(major, minor, build);
        return new Version(major, minor, build, revision);
    }

    private static LanguageVersionState CompareVersion(Version recommended, Version? application)
    {
        if (application is null) return LanguageVersionState.Unknown;
        // Treat 0.3.0 and 0.3.0.0 as the same product version; ProductVersion may include a
        // trailing revision that the translator did not write.
        var comparison = Normalize(recommended).CompareTo(Normalize(application));
        return comparison switch
        {
            0 => LanguageVersionState.Same,
            < 0 => LanguageVersionState.LanguageOlder,
            _ => LanguageVersionState.LanguageNewer,
        };
    }

    private static Version Normalize(Version version)
        => new(version.Major, version.Minor, Math.Max(0, version.Build), Math.Max(0, version.Revision));

    private static void ValidateRange(int totalLength, int offset, int length, string field)
    {
        if ((uint)offset > (uint)totalLength || (uint)length > (uint)(totalLength - offset))
            throw new InvalidDataException($"Language {field} exceeds the file length.");
    }

    private readonly record struct Entry(int Offset, int ByteLength);
}

public sealed class LanguageCatalog
{
    private readonly List<LanguageFile> _files;
    private readonly Dictionary<Guid, LanguageFile> _byId;

    private LanguageCatalog(string directoryPath, List<LanguageFile> files, List<string> warnings)
    {
        DirectoryPath = directoryPath;
        _files = files;
        Warnings = warnings;
        _byId = [];
        foreach (var file in files)
        {
            _byId.TryAdd(file.Info.Id, file);
        }
        Languages = [.. files.Select(static file => file.Info)];
    }

    public string DirectoryPath { get; }
    public IReadOnlyList<LanguageInfo> Languages { get; }
    public IReadOnlyList<string> Warnings { get; }

    public static LanguageCatalog Load(string directoryPath, Version? applicationVersion = null)
    {
        var warnings = new List<string>();
        var files = new List<LanguageFile>();
        var path = string.IsNullOrWhiteSpace(directoryPath) ? string.Empty : Path.GetFullPath(directoryPath);
        if (path.Length != 0 && Directory.Exists(path))
        {
            try
            {
                foreach (var filePath in Directory.EnumerateFiles(path, "*" + LanguageFileFormat.Extension,
                             SearchOption.TopDirectoryOnly))
                {
                    try
                    {
                        files.Add(LanguageFile.Load(filePath, applicationVersion));
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
                        InvalidDataException or ArgumentException or NotSupportedException or OverflowException)
                    {
                        warnings.Add($"{Path.GetFileName(filePath)}: {ex.Message}");
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
                ArgumentException or NotSupportedException)
            {
                warnings.Add(ex.Message);
            }
        }

        var seenIds = new HashSet<Guid>();
        foreach (var file in files)
        {
            if (!seenIds.Add(file.Info.Id))
                warnings.Add($"Duplicate language id {file.Info.Id:D}: {Path.GetFileName(file.Info.FilePath)}.");
        }
        files.Sort(static (left, right) =>
        {
            var name = StringComparer.CurrentCultureIgnoreCase.Compare(
                left.Info.DisplayName, right.Info.DisplayName);
            return name != 0 ? name : StringComparer.OrdinalIgnoreCase.Compare(left.Info.FilePath, right.Info.FilePath);
        });
        return new LanguageCatalog(path, files, warnings);
    }

    public LanguageFile? FindFile(Guid id) => _byId.GetValueOrDefault(id);
}

/// <summary>
/// The app/map-facing read-only translation service. Selection is by the language file GUID stored
/// in settings. Lookup is deliberately loose: missing keys return <c>i.&lt;key&gt;</c>.
/// </summary>
public sealed class LanguageService
{
    private readonly LanguageCatalog _catalog;
    private LanguageFile? _current;

    public LanguageService(LanguageCatalog catalog)
    {
        _catalog = catalog;
        Select(Guid.Empty);
    }

    public LanguageCatalog Catalog => _catalog;
    public IReadOnlyList<LanguageInfo> Languages => _catalog.Languages;
    public LanguageInfo? Current => _current?.Info;

    public bool Select(Guid id)
    {
        var exact = _catalog.FindFile(id);
        if (exact is not null)
        {
            _current = exact;
            return true;
        }
        var fallback = _catalog.FindFile(Guid.Empty);
        if (fallback is null && _catalog.Languages.Count > 0)
            fallback = _catalog.FindFile(_catalog.Languages[0].Id);
        _current = fallback;
        return false;
    }

    public string GetTranslatedString(string key, params object?[] args)
    {
        try
        {
            if (_current is not null && _current.TryGetValue(key, out var value))
                return args.Length == 0 ? new string(value) : SafeFormat(value, args);
        }
        catch (Exception)
        {
            // Translation lookup must never break a UI path.
        }
        return "i." + key;
    }

    private static string SafeFormat(ReadOnlySpan<char> template, object?[] args)
    {
        var builder = new StringBuilder(template.Length + 16);
        for (var index = 0; index < template.Length; index++)
        {
            var current = template[index];
            if (current == '{')
            {
                if (index + 1 < template.Length && template[index + 1] == '{')
                {
                    builder.Append('{');
                    index++;
                    continue;
                }
                if (TryAppendPlaceholder(template, ref index, args, builder)) continue;
                builder.Append('{');
                continue;
            }
            if (current == '}')
            {
                if (index + 1 < template.Length && template[index + 1] == '}')
                {
                    builder.Append('}');
                    index++;
                    continue;
                }
                builder.Append('}');
                continue;
            }
            builder.Append(current);
        }
        return builder.ToString();
    }

    private static bool TryAppendPlaceholder(ReadOnlySpan<char> template, ref int index,
        object?[] args, StringBuilder builder)
    {
        var start = index;
        var cursor = index + 1;
        if (cursor >= template.Length || !char.IsAsciiDigit(template[cursor])) return false;

        var argumentIndex = 0;
        while (cursor < template.Length && char.IsAsciiDigit(template[cursor]))
        {
            argumentIndex = checked(argumentIndex * 10 + (template[cursor] - '0'));
            cursor++;
        }

        var alignment = 0;
        if (cursor < template.Length && template[cursor] == ',')
        {
            cursor++;
            var negative = false;
            if (cursor < template.Length && (template[cursor] == '-' || template[cursor] == '+'))
            {
                negative = template[cursor] == '-';
                cursor++;
            }
            var hasDigits = false;
            while (cursor < template.Length && char.IsAsciiDigit(template[cursor]))
            {
                hasDigits = true;
                alignment = checked(alignment * 10 + (template[cursor] - '0'));
                cursor++;
            }
            if (!hasDigits) return false;
            if (negative) alignment = -alignment;
        }

        string? format = null;
        if (cursor < template.Length && template[cursor] == ':')
        {
            cursor++;
            var formatStart = cursor;
            while (cursor < template.Length && template[cursor] != '}') cursor++;
            if (cursor >= template.Length) return false;
            format = template[formatStart..cursor].ToString();
        }

        if (cursor >= template.Length || template[cursor] != '}') return false;
        cursor++;
        index = cursor - 1;

        if ((uint)argumentIndex >= (uint)args.Length)
        {
            builder.Append(template[start..cursor]);
            return true;
        }

        var argument = args[argumentIndex];
        string text;
        if (argument is null) text = string.Empty;
        else if (format is not null && argument is IFormattable formattable)
            text = formattable.ToString(format, CultureInfo.CurrentCulture) ?? string.Empty;
        else
            text = argument.ToString() ?? string.Empty;

        if (alignment > text.Length) builder.Append(' ', alignment - text.Length);
        builder.Append(text);
        if (alignment < 0 && -alignment > text.Length) builder.Append(' ', -alignment - text.Length);
        return true;
    }
}
