using UnityAssetExplorer.I18n;

namespace UnityAssetExplorer.Map;

public sealed partial class MapMainForm
{
    private bool _languageWarningShown;

    private void ShowLanguageStartupWarning()
    {
        if (_languageWarningShown) return;
        _languageWarningShown = true;
        var language = MapI18n.Current;
        string? versionWarning = language?.VersionState switch
        {
            LanguageVersionState.LanguageNewer => MapI18n.T("map.language.tooNew",
                language.DisplayName, language.RecommendedVersion, MapI18n.ProductVersion),
            LanguageVersionState.LanguageOlder => MapI18n.T("map.language.tooOld",
                language.DisplayName, language.RecommendedVersion, MapI18n.ProductVersion),
            _ => null,
        };
        if (versionWarning is null && _languageWarnings.Count == 0) return;
        var message = versionWarning ?? string.Empty;
        if (_languageWarnings.Count > 0)
        {
            if (message.Length > 0) message += Environment.NewLine + Environment.NewLine;
            message += MapI18n.T("map.language.loadWarnings",
                string.Join(Environment.NewLine, _languageWarnings));
        }
        MessageBox.Show(this, message, MapI18n.T("map.menu.language"),
            MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }

    private void RebuildLanguageMenu()
    {
        foreach (var item in _languageMenu.DropDownItems.OfType<ToolStripItem>().ToArray())
            item.Dispose();
        _languageMenu.DropDownItems.Clear();

        var settingsLanguage = Guid.TryParse(_settings.LanguageId, out var savedId) ? savedId : Guid.Empty;
        var catalog = MapI18n.ScanLanguages();
        if (catalog.Languages.Count == 0)
        {
            _languageMenu.DropDownItems.Add(new ToolStripMenuItem(MapI18n.T("map.language.none"))
            {
                Enabled = false,
            });
            return;
        }

        foreach (var language in catalog.Languages)
        {
            var item = new ToolStripMenuItem(language.DisplayName)
            {
                Tag = language.Id,
                Checked = language.Id == settingsLanguage,
                ToolTipText = Path.GetFileName(language.FilePath) + Environment.NewLine +
                    MapI18n.T("map.language.fileVersion", language.RecommendedVersion),
            };
            item.Click += (_, _) => OnLanguageSelected(language);
            _languageMenu.DropDownItems.Add(item);
        }
    }

    private void OnLanguageSelected(LanguageInfo language)
    {
        if (Guid.TryParse(_settings.LanguageId, out var current) && current == language.Id) return;
        _settings.LanguageId = language.Id.ToString("D");
        MapSettingsStore.Save(_settings);

        var message = MapI18n.T("map.language.restart");
        switch (language.VersionState)
        {
            case LanguageVersionState.LanguageNewer:
                message = MapI18n.T("map.language.tooNew", language.DisplayName,
                    language.RecommendedVersion, MapI18n.ProductVersion) + Environment.NewLine + Environment.NewLine + message;
                break;
            case LanguageVersionState.LanguageOlder:
                message = MapI18n.T("map.language.tooOld", language.DisplayName,
                    language.RecommendedVersion, MapI18n.ProductVersion) + Environment.NewLine + Environment.NewLine + message;
                break;
        }
        MessageBox.Show(this, message, MapI18n.T("map.menu.options.language"),
            MessageBoxButtons.OK, MessageBoxIcon.Information);
    }
}
