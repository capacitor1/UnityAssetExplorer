using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace UnityAssetExplorer.App.Settings;

/// <summary>One user-selectable UnityCN key. The on-disk shape is <c>{ "name": ..., "key": ... }</c>.</summary>
internal sealed class UnityCnKeyEntry
{
    /// <summary>Internal stable GUID used by settings; not a user-facing identifier.</summary>
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    /// <summary>16-byte AES key as 32 hexadecimal characters.</summary>
    [JsonPropertyName("key")]
    public string Key { get; set; } = string.Empty;

    /// <summary>Parsed <see cref="Id"/>; empty when the entry has not been normalized.</summary>
    [JsonIgnore]
    public Guid IdValue => Guid.TryParse(Id, out var id) ? id : Guid.Empty;
}

/// <summary>
/// Host-side UnityCN key list stored at <c>&lt;program&gt;/storage/cnkeys.json</c>. The file is an
/// array of named keys; settings only persist the selected array index, so editing or adding keys
/// never requires rewriting the settings schema. A missing/invalid file yields an empty list and
/// a warning instead of blocking startup.
/// </summary>
internal sealed class UnityCnKeyStore
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private UnityCnKeyStore(string path, List<UnityCnKeyEntry> entries, string? warning)
    {
        Path = path;
        Entries = entries;
        Warning = warning;
    }

    public string Path { get; }

    public List<UnityCnKeyEntry> Entries { get; set; }

    /// <summary>Load problem, if any; the list is still empty and usable.</summary>
    public string? Warning { get; }

    public static string DefaultPath =>
        System.IO.Path.Combine(AppContext.BaseDirectory, "storage", "cnkeys.json");

    public static UnityCnKeyStore Load(string? path = null)
    {
        path ??= DefaultPath;
        try
        {
            if (!File.Exists(path))
            {
                return new UnityCnKeyStore(path, [], null);
            }

            var entries = JsonSerializer.Deserialize<List<UnityCnKeyEntry>>(File.ReadAllText(path),
                SerializerOptions);
            if (entries is null)
            {
                throw new JsonException("The UnityCN key list is null.");
            }

            var usedIds = new HashSet<Guid>();
            for (var i = 0; i < entries.Count; i++)
            {
                var entry = entries[i];
                if (entry is null)
                {
                    entries[i] = new UnityCnKeyEntry();
                    entry = entries[i];
                }

                entry.Name ??= string.Empty;
                entry.Key ??= string.Empty;
                NormalizeId(entry, usedIds);
            }

            return new UnityCnKeyStore(path, entries, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            return new UnityCnKeyStore(path, [],
                $"UnityCN key list '{path}' could not be loaded: {ex.Message}");
        }
    }

    /// <summary>Resolves one internal key id to raw key bytes, validating hex length without guessing.</summary>
    public bool TryGetKey(Guid id, out byte[]? key, out string? error)
    {
        key = null;
        if (id == Guid.Empty)
        {
            error = "No UnityCN key is selected.";
            return false;
        }

        var index = IndexOf(id);
        if (index < 0)
        {
            error = $"UnityCN key id '{id:D}' is not present in the key list.";
            return false;
        }

        var entry = Entries[index];
        if (string.IsNullOrWhiteSpace(entry.Key))
        {
            error = $"UnityCN key '{DisplayName(entry, index)}' is empty.";
            return false;
        }

        try
        {
            var bytes = Convert.FromHexString(entry.Key.Trim());
            if (bytes.Length != 16)
            {
                error = $"UnityCN key '{DisplayName(entry, index)}' is {bytes.Length} bytes; 16 are required.";
                return false;
            }

            key = bytes;
            error = null;
            return true;
        }
        catch (FormatException)
        {
            error = $"UnityCN key '{DisplayName(entry, index)}' is not valid hexadecimal.";
            return false;
        }
    }

    /// <summary>Index of an internal key id, or -1 when the id is empty or removed.</summary>
    public int IndexOf(Guid id)
    {
        if (id == Guid.Empty) return -1;
        for (var index = 0; index < Entries.Count; index++)
        {
            if (Entries[index].IdValue == id) return index;
        }

        return -1;
    }

    public string DisplayNameAt(Guid id)
    {
        var index = IndexOf(id);
        return index >= 0 ? DisplayName(Entries[index], index) : "(none)";
    }

    private static string DisplayName(UnityCnKeyEntry entry, int index) =>
        string.IsNullOrWhiteSpace(entry.Name) ? $"Key {index + 1}" : entry.Name;

    private static void NormalizeId(UnityCnKeyEntry entry, HashSet<Guid> used)
    {
        if (!Guid.TryParse(entry.Id, out var id) || id == Guid.Empty || !used.Add(id))
        {
            do
            {
                id = Guid.NewGuid();
            }
            while (!used.Add(id));
        }

        entry.Id = id.ToString("D").ToLowerInvariant();
    }

    /// <summary>Writes the current list atomically; a failed save never truncates the old file.</summary>
    public void Save()
    {
        // If load reported a problem, keep the original bytes before replacing them so a typo or
        // format from an older tool cannot silently erase existing keys.
        if (Warning is not null)
        {
            BackupInvalid();
        }

        var directory = System.IO.Path.GetDirectoryName(Path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var temporary = Path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, Entries, SerializerOptions);
            }

            File.Move(temporary, Path, overwrite: true);
        }
        catch
        {
            TryDelete(temporary);
            throw;
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A locked temporary file stays behind; the original save error is already propagating.
        }
    }

    private void BackupInvalid()
    {
        try
        {
            if (!File.Exists(Path)) return;
            var backup = Path + ".invalid-" +
                DateTime.UtcNow.ToString("yyyyMMddHHmmssfff", System.Globalization.CultureInfo.InvariantCulture) +
                "-" + Guid.NewGuid().ToString("N")[..8];
            File.Copy(Path, backup, overwrite: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            // A failed backup must not prevent an explicit user save.
        }
    }
}
