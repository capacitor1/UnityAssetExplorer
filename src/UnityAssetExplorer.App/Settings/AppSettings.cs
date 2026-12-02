using System.Text.Json;
using System.Text.Json.Serialization;
using UnityAssetExplorer.Core.Assets.Texture2D;
using UnityAssetExplorer.Core.Assets.Texture3D;
using UnityAssetExplorer.Core.Export;
using UnityAssetExplorer.Core.IO.Cache;

namespace UnityAssetExplorer.App.Settings;

/// <summary>
/// Host-only preferences. Asset parsing/export options are copied into Core records when a run
/// starts; none of these fields changes Core behaviour by itself.
/// </summary>
internal sealed class AppSettings
{
    internal const int CurrentSchemaVersion = 2;

    public string ProfileId { get; set; } = "unity.standard";

    /// <summary>
    /// Internal UnityCN key id in <c>storage/cnkeys.json</c>. Guid.Empty means no key selected;
    /// values that cannot parse as a Guid are invalid settings and are repaired to Guid.Empty.
    /// </summary>
    public string UnityCnKeyId { get; set; } = Guid.Empty.ToString("D");

    /// <summary>Language file GUID under storage/i18n. Guid.Empty is the English/default file.</summary>
    public string LanguageId { get; set; } = Guid.Empty.ToString("D");

    /// <summary>Legacy index migration only; omitted from new settings files.</summary>
    [JsonPropertyName("UnityCnKeyIndex")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? LegacyUnityCnKeyIndex { get; set; }

    public bool PreviewEnabled { get; set; } = true;

    public bool DisplayAssetInfo { get; set; } = true;

    /// <summary>Automatic memory reclaim after large operations; off by default so it never causes a pause.</summary>
    public bool AutoMemoryReclaim { get; set; }

    /// <summary>Automatic memory reclaim also trims the Windows working set.</summary>
    public bool AggressiveMemoryReclaim { get; set; }

    public ExportLayout Layout { get; set; } = ExportLayout.ByTypeName;

    public bool RestoreTextAssetExtension { get; set; } = true;

    public bool PreferOriginalLive2DTextAssets { get; set; } = true;

    public int MaxDegreeOfParallelism { get; set; } = Environment.ProcessorCount;

    /// <summary>Session-only Managed folder; deliberately never serialized to settings.json.</summary>
    [JsonIgnore]
    public string? AssemblyDirectory { get; set; }

    public bool BindAnimatorAnimationClips { get; set; }
    public ModelTextureStorage ModelTextureStorage { get; set; } = ModelTextureStorage.External;
    public AnimatorExportFormat AnimatorExportFormat { get; set; } = AnimatorExportFormat.Gltf;
    public AudioClipExportFormat AudioClipExportFormat { get; set; } = AudioClipExportFormat.OriginalPayload;

    /// <summary>Standalone Texture3D container; DDS is the default, KTX2 is the alternative.</summary>
    public Texture3DExportFormat Texture3DExportFormat { get; set; } = Texture3DExportFormat.Dds;

    /// <summary>Alternative managed BCn decoder. Built-in stays the validated default.</summary>
    public BcDecoderBackend BcDecoder { get; set; } = BcDecoderBackend.BuiltIn;

    /// <summary>Export RGBAHalf/ASTC HDR textures as Radiance .hdr instead of 8-bit PNG.</summary>
    public bool PreserveHdrTextures { get; set; } = true;

    public CacheOptions Cache { get; set; } = new();

    /// <summary>Settings schema for one-time cache-default migrations.</summary>
    public int SchemaVersion { get; set; }

    public string? LastOpenDirectory { get; set; }

    public string? LastExportDirectory { get; set; }
    public AppSettings Snapshot() => (AppSettings)MemberwiseClone();

    /// <summary>Old settings keep their exact old defaults only; custom values are not overwritten.</summary>
    internal void Migrate()
    {
        if (SchemaVersion >= CurrentSchemaVersion || Cache is null) return;
        const long oldRollover = 128L << 20;
        const int oldReadStreams = 4;
        Cache = Cache with
        {
            DiskBlockRolloverSize = Cache.DiskBlockRolloverSize == oldRollover ? 1L << 30 : Cache.DiskBlockRolloverSize,
            ReadStreamCount = Cache.ReadStreamCount == oldReadStreams ? 8 : Cache.ReadStreamCount,
        };
        SchemaVersion = CurrentSchemaVersion;
    }
}

/// <summary>Settings are stored exactly at &lt;program&gt;/storage/settings.json; no roaming fallback.</summary>
internal static class AppSettingsStore
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        Converters = { new FallbackEnumConverterFactory() },
    };
    private static bool _enumFallbackUsed;

    /// <summary>
    /// Reads enums as strings but maps an unknown/removed value to the enum default instead of
    /// failing the whole settings object. The load path still backs up the original file.
    /// </summary>
    private sealed class FallbackEnumConverterFactory : JsonConverterFactory
    {
        public override bool CanConvert(Type typeToConvert) => typeToConvert.IsEnum;

        public override JsonConverter CreateConverter(Type typeToConvert, JsonSerializerOptions options)
            => (JsonConverter)Activator.CreateInstance(
                typeof(FallbackEnumConverter<>).MakeGenericType(typeToConvert))!;
    }

    private sealed class FallbackEnumConverter<T> : JsonConverter<T> where T : struct, Enum
    {
        public override T Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.String &&
                Enum.TryParse<T>(reader.GetString(), ignoreCase: true, out var textValue) &&
                Enum.IsDefined(textValue))
                return textValue;
            if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out var number) &&
                Enum.IsDefined<T>((T)Enum.ToObject(typeof(T), number)))
                return (T)Enum.ToObject(typeof(T), number);
            _enumFallbackUsed = true;
            reader.Skip();
            return default;
        }

        public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options)
            => writer.WriteStringValue(value.ToString());
    }

    public static string SettingsPath { get; } = ResolvePath();

    public static AppSettings Load() => Load(SettingsPath, out _);

    public static AppSettings Load(string path, out string? warning)
    {
        warning = null;
        try
        {
            if (!File.Exists(path))
            {
                return new AppSettings { SchemaVersion = AppSettings.CurrentSchemaVersion };
            }

            using var stream = File.OpenRead(path);
            _enumFallbackUsed = false;
            var settings = JsonSerializer.Deserialize<AppSettings>(stream, SerializerOptions) ?? throw new JsonException("Configuration is null.");
            settings.Migrate();
            var repaired = _enumFallbackUsed;
            if (string.IsNullOrWhiteSpace(settings.ProfileId))
            {
                settings.ProfileId = new AppSettings().ProfileId;
                repaired = true;
            }
            else if (!Core.Games.GamePluginRegistry.IsImplemented(settings.ProfileId))
            {
                settings.ProfileId = new AppSettings().ProfileId;
                repaired = true;
            }
            var hasUnityCnKeyId = Guid.TryParse(settings.UnityCnKeyId, out var unityCnKeyId);
            if (!hasUnityCnKeyId)
            {
                unityCnKeyId = Guid.Empty;
            }

            var legacyIndex = settings.LegacyUnityCnKeyIndex;
            settings.LegacyUnityCnKeyIndex = null;
            if (unityCnKeyId == Guid.Empty && legacyIndex is int legacy)
            {
                if (legacy >= 0)
                {
                    var keyStore = UnityCnKeyStore.Load();
                    if (legacy < keyStore.Entries.Count && keyStore.Entries[legacy].IdValue != Guid.Empty)
                    {
                        unityCnKeyId = keyStore.Entries[legacy].IdValue;
                        try
                        {
                            // Persist the generated/checked ids so the migrated selection stays stable.
                            keyStore.Save();
                        }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                        {
                            repaired = true;
                        }
                    }
                    else
                    {
                        repaired = true;
                    }
                }
                else if (legacy < -1)
                {
                    repaired = true;
                }
            }

            if (!hasUnityCnKeyId && settings.UnityCnKeyId is not null)
            {
                repaired = true;
            }

            settings.UnityCnKeyId = unityCnKeyId.ToString("D");
            if (settings.Cache is null)
            {
                settings.Cache = new CacheOptions();
                repaired = true;
            }
            else
            {
                var cache = settings.Cache;
                if (string.IsNullOrWhiteSpace(cache.Root)) { cache = cache with { Root = new CacheOptions().Root }; repaired = true; }
                if (cache.DiskBlockRolloverSize <= 0) { cache = cache with { DiskBlockRolloverSize = new CacheOptions().DiskBlockRolloverSize }; repaired = true; }
                if (cache.ReadStreamCount < 0) { cache = cache with { ReadStreamCount = new CacheOptions().ReadStreamCount }; repaired = true; }
                if (cache.WriteLaneCount <= 0) { cache = cache with { WriteLaneCount = new CacheOptions().WriteLaneCount }; repaired = true; }
                settings.Cache = cache;
            }
            if (!Enum.IsDefined(settings.Layout)) { settings.Layout = ExportLayout.ByTypeName; repaired = true; }
            if (settings.MaxDegreeOfParallelism <= 0 && settings.MaxDegreeOfParallelism != -1)
            { settings.MaxDegreeOfParallelism = Environment.ProcessorCount; repaired = true; }
            if (!Enum.IsDefined(settings.ModelTextureStorage)) { settings.ModelTextureStorage = ModelTextureStorage.External; repaired = true; }
            if (!Enum.IsDefined(settings.AnimatorExportFormat)) { settings.AnimatorExportFormat = AnimatorExportFormat.Gltf; repaired = true; }
            if (!Enum.IsDefined(settings.AudioClipExportFormat)) { settings.AudioClipExportFormat = AudioClipExportFormat.OriginalPayload; repaired = true; }
            if (!Enum.IsDefined(settings.Texture3DExportFormat)) { settings.Texture3DExportFormat = Texture3DExportFormat.Dds; repaired = true; }
            if (!Enum.IsDefined(settings.BcDecoder)) { settings.BcDecoder = BcDecoderBackend.BuiltIn; repaired = true; }
            if (!Guid.TryParse(settings.LanguageId, out _))
            {
                settings.LanguageId = Guid.Empty.ToString("D");
                repaired = true;
            }
            if (repaired)
            {
                BackupInvalid(path);
                warning = AppI18n.T("app.settings.repaired", path);
            }
            return settings;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
        {
            BackupInvalid(path);
            warning = AppI18n.T("app.settings.loadFailed", path, ex.Message);
            return new AppSettings();
        }
    }

    private static void BackupInvalid(string path)
    {
        try
        {
            if (!File.Exists(path)) return;
            var backup = path + ".invalid-" + DateTime.UtcNow.ToString("yyyyMMddHHmmss", System.Globalization.CultureInfo.InvariantCulture);
            File.Copy(path, backup, overwrite: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            // A failed backup must not prevent loading repaired/default settings.
        }
    }

    public static void Save(AppSettings settings) => Save(settings, SettingsPath);

    public static void Save(AppSettings settings, string path)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            settings.SchemaVersion = AppSettings.CurrentSchemaVersion;
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                JsonSerializer.Serialize(stream, settings, SerializerOptions);
            File.Move(temporary, path, overwrite: true);
        }
        catch
        {
            // Best-effort cleanup must never replace the reason the save failed.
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

    private static string ResolvePath()
        => Path.Combine(AppContext.BaseDirectory, "storage", "settings.json");
}
