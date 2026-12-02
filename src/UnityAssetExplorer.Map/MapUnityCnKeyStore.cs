using System.Text.Json;
using System.Text.Json.Serialization;

namespace UnityAssetExplorer.Map;

internal sealed class MapUnityCnKeyEntry
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("key")]
    public string Key { get; set; } = string.Empty;

    [JsonIgnore]
    public Guid IdValue => Guid.TryParse(Id, out var id) ? id : Guid.Empty;
}

internal sealed class MapUnityCnKeyStore
{
    private MapUnityCnKeyStore(List<MapUnityCnKeyEntry> entries, string? warning)
    {
        Entries = entries;
        Warning = warning;
    }

    public IReadOnlyList<MapUnityCnKeyEntry> Entries { get; }
    public string? Warning { get; }

    public static string DefaultPath => Path.Combine(AppContext.BaseDirectory, "storage", "cnkeys.json");

    public static MapUnityCnKeyStore Load()
    {
        try
        {
            var path = DefaultPath;
            if (!File.Exists(path)) return new([], null);
            var entries = JsonSerializer.Deserialize<List<MapUnityCnKeyEntry>>(File.ReadAllText(path)) ?? [];
            var used = new HashSet<Guid>();
            foreach (var entry in entries)
            {
                entry.Name ??= string.Empty;
                entry.Key ??= string.Empty;
                if (!Guid.TryParse(entry.Id, out var id) || id == Guid.Empty || !used.Add(id))
                {
                    do { id = Guid.NewGuid(); } while (!used.Add(id));
                    entry.Id = id.ToString("D").ToLowerInvariant();
                }
            }
            return new(entries, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            return new([], MapI18n.T("map.key.listLoadFailed", ex.Message));
        }
    }

    public bool TryGetKey(Guid id, out byte[]? key, out string? error)
    {
        key = null;
        if (id == Guid.Empty)
        {
            error = MapI18n.T("map.key.noneSelected");
            return false;
        }
        var entry = Entries.FirstOrDefault(value => value.IdValue == id);
        if (entry is null)
        {
            error = MapI18n.T("map.key.notFound", id);
            return false;
        }
        try
        {
            key = Convert.FromHexString(entry.Key.Trim());
            if (key.Length != 16)
            {
                error = MapI18n.T("map.key.badLength", DisplayName(entry), key.Length);
                key = null;
                return false;
            }
            error = null;
            return true;
        }
        catch (FormatException)
        {
            error = MapI18n.T("map.key.badHex", DisplayName(entry));
            return false;
        }
    }

    public string DisplayName(Guid id)
    {
        var entry = Entries.FirstOrDefault(value => value.IdValue == id);
        return entry is null ? MapI18n.T("common.none") : DisplayName(entry);
    }

    public static string DisplayName(MapUnityCnKeyEntry entry)
        => string.IsNullOrWhiteSpace(entry.Name) ? MapI18n.T("map.key.unnamed") : entry.Name;
}
