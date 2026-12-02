using System.Globalization;
using System.Text.Json;

namespace UnityAssetExplorer.Map;

internal sealed class MapSettings
{
    public string? LastMapPath { get; set; }
    public string? LastBuildRoot { get; set; }
    public string? LastExportDirectory { get; set; }
    public string? LastPluginId { get; set; }
    public string? LastDiffOldPath { get; set; }
    public string? LastDiffNewPath { get; set; }
    public string UnityCnKeyId { get; set; } = Guid.Empty.ToString("D");
    public string LanguageId { get; set; } = Guid.Empty.ToString("D");
    public int MaxDegreeOfParallelism { get; set; } = Environment.ProcessorCount;
}

internal static class MapSettingsStore
{
    private static readonly JsonSerializerOptions SerializerOptions = new() { WriteIndented = true };
    public static string SettingsPath => Path.Combine(AppContext.BaseDirectory, "storage", "map-settings.json");

    public static MapSettings Load()
    {
        try
        {
            if (!File.Exists(SettingsPath)) return new();
            return JsonSerializer.Deserialize<MapSettings>(File.ReadAllText(SettingsPath)) ?? new();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return new();
        }
    }

    public static void Save(MapSettings settings)
    {
        try
        {
            var directory = Path.GetDirectoryName(SettingsPath);
            if (directory is not null) Directory.CreateDirectory(directory);
            File.WriteAllText(SettingsPath, JsonSerializer.Serialize(settings, SerializerOptions));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Settings are convenience state; a read-only install must not block the map.
        }
    }
}
