using System.Text;
using UnityAssetExplorer.I18n;

namespace UnityAssetExplorer.LangEditor;

/// <summary>
/// Human-readable language source. The repository stores only these TSV files; the runtime
/// <c>.ulang</c> binary is generated from them by <c>compile</c> during publish or local testing.
/// </summary>
internal sealed record LanguageTextDocument(
    Guid Id,
    string DisplayName,
    Version RecommendedVersion,
    SortedDictionary<string, string> Entries);

internal static class LanguageTextFile
{
    public const string Extension = ".tsv";

    public static bool IsTextFile(string path)
        => string.Equals(Path.GetExtension(path), Extension, StringComparison.OrdinalIgnoreCase);

    public static LanguageTextDocument Load(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        Guid? id = null;
        string? displayName = null;
        Version? version = null;
        var entries = new SortedDictionary<string, string>(StringComparer.Ordinal);
        var lineNumber = 0;

        foreach (var line in File.ReadLines(path))
        {
            lineNumber++;
            if (line.Length == 0) continue;
            if (line[0] == '#')
            {
                if (TryReadMetadata(line, "id", out var idText))
                {
                    if (id is not null) throw new InvalidDataException($"{path}: duplicate # id metadata.");
                    if (!Guid.TryParse(idText, out var parsed)) throw new InvalidDataException($"{path}: invalid # id '{idText}'.");
                    id = parsed;
                }
                else if (TryReadMetadata(line, "name", out var nameText))
                {
                    if (displayName is not null) throw new InvalidDataException($"{path}: duplicate # name metadata.");
                    if (string.IsNullOrWhiteSpace(nameText)) throw new InvalidDataException($"{path}: empty # name metadata.");
                    displayName = nameText;
                }
                else if (TryReadMetadata(line, "version", out var versionText))
                {
                    if (version is not null) throw new InvalidDataException($"{path}: duplicate # version metadata.");
                    if (!Version.TryParse(versionText, out var parsed)) throw new InvalidDataException($"{path}: invalid # version '{versionText}'.");
                    version = parsed;
                }

                continue;
            }

            var tab = line.IndexOf('\t');
            if (tab <= 0)
            {
                throw new InvalidDataException($"{path}:{lineNumber}: expected key<TAB>value.");
            }

            var key = line[..tab];
            LanguageFileWriter.ValidateKey(key);
            var value = Unescape(line[(tab + 1)..]);
            if (!entries.TryAdd(key, value))
            {
                throw new InvalidDataException($"{path}:{lineNumber}: duplicate key '{key}'.");
            }
        }

        if (id is null) throw new InvalidDataException($"{path}: missing '# id: <guid>' metadata.");
        if (displayName is null) throw new InvalidDataException($"{path}: missing '# name: <display name>' metadata.");
        if (version is null) throw new InvalidDataException($"{path}: missing '# version: <version>' metadata.");
        return new LanguageTextDocument(id.Value, displayName, version, entries);
    }

    public static void Save(string path, Guid id, string displayName, Version version,
        IReadOnlyDictionary<string, string> entries)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentException.ThrowIfNullOrWhiteSpace(displayName);
        ArgumentNullException.ThrowIfNull(entries);
        if (displayName.Contains('\r') || displayName.Contains('\n'))
        {
            throw new InvalidDataException("Display name cannot contain a newline.");
        }

        var text = new StringBuilder();
        text.Append("# UnityAssetExplorer language source\n");
        text.Append("# id: ").Append(id.ToString("D")).Append('\n');
        text.Append("# name: ").Append(displayName.Trim()).Append('\n');
        text.Append("# version: ").Append(version).Append('\n');
        text.Append("# key\tvalue (\\n, \\r, \\t and \\\\ are escaped)\n");
        foreach (var pair in entries.OrderBy(static pair => pair.Key, StringComparer.Ordinal))
        {
            LanguageFileWriter.ValidateKey(pair.Key);
            text.Append(pair.Key).Append('\t').Append(Escape(pair.Value ?? string.Empty)).Append('\n');
        }

        var fullPath = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
        var temporary = fullPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, text.ToString(), new UTF8Encoding(false));
            File.Move(temporary, fullPath, overwrite: true);
        }
        catch
        {
            try { if (File.Exists(temporary)) File.Delete(temporary); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            throw;
        }
    }

    public static string Escape(string value)
        => value.Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("\r", "\\r", StringComparison.Ordinal)
            .Replace("\n", "\\n", StringComparison.Ordinal)
            .Replace("\t", "\\t", StringComparison.Ordinal);

    public static string Unescape(string value)
    {
        if (!value.Contains('\\')) return value;
        var builder = new StringBuilder(value.Length);
        for (var i = 0; i < value.Length; i++)
        {
            if (value[i] != '\\' || i + 1 >= value.Length)
            {
                builder.Append(value[i]);
                continue;
            }

            i++;
            builder.Append(value[i] switch
            {
                'n' => '\n',
                'r' => '\r',
                't' => '\t',
                '\\' => '\\',
                _ => value[i],
            });
        }

        return builder.ToString();
    }

    private static bool TryReadMetadata(string line, string name, out string value)
    {
        var prefix = "# " + name + ":";
        if (line.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            value = line[prefix.Length..].Trim();
            return true;
        }

        // Tolerate the compact "#id:" spelling so hand-edited sources are not rejected for a
        // missing space after '#'.
        prefix = "#" + name + ":";
        if (line.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            value = line[prefix.Length..].Trim();
            return true;
        }

        value = string.Empty;
        return false;
    }
}
