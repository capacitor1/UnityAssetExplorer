using UnityAssetExplorer.I18n;

namespace UnityAssetExplorer.Map;

/// <summary>Map-owned translation entry point; the App and Map keep independent language folders.</summary>
internal static class MapI18n
{
    private static LanguageService _service = new(LanguageCatalog.Load(string.Empty));

    public static string LanguageDirectory => Path.Combine(AppContext.BaseDirectory, "storage", "i18n");
    public static Version ProductVersion => ParseProductVersion(Application.ProductVersion);
    public static LanguageInfo? Current => _service.Current;
    public static IReadOnlyList<LanguageInfo> Languages => _service.Languages;

    public static void Initialize(Guid selected, out bool exactMatch, out IReadOnlyList<string> warnings)
    {
        var catalog = LanguageCatalog.Load(LanguageDirectory, ProductVersion);
        _service = new LanguageService(catalog);
        exactMatch = _service.Select(selected);
        warnings = catalog.Warnings;
    }

    public static LanguageCatalog ScanLanguages() => LanguageCatalog.Load(LanguageDirectory, ProductVersion);

    public static string T(string key, params object?[] args) => _service.GetTranslatedString(key, args);

    private static Version ParseProductVersion(string text)
    {
        var clean = text.Split('+', '-')[0];
        if (Version.TryParse(clean, out var parsed)) return parsed;
        var assembly = typeof(MapI18n).Assembly.GetName().Version;
        return assembly ?? new Version(0, 0);
    }
}
