namespace UnityAssetExplorer.App;

public sealed partial class MainForm
{
    private bool _languageWarningShown;

    private void ShowLanguageStartupWarning()
    {
        if (_languageWarningShown) return;
        _languageWarningShown = true;
        var language = AppI18n.Current;
        string? versionWarning = language?.VersionState switch
        {
            UnityAssetExplorer.I18n.LanguageVersionState.LanguageNewer => AppI18n.T("app.language.tooNew",
                language.DisplayName, language.RecommendedVersion, AppI18n.ProductVersion),
            UnityAssetExplorer.I18n.LanguageVersionState.LanguageOlder => AppI18n.T("app.language.tooOld",
                language.DisplayName, language.RecommendedVersion, AppI18n.ProductVersion),
            _ => null,
        };
        if (versionWarning is null && _languageWarnings.Count == 0) return;
        var message = versionWarning ?? string.Empty;
        if (_languageWarnings.Count > 0)
        {
            if (message.Length > 0) message += Environment.NewLine + Environment.NewLine;
            message += AppI18n.T("app.language.loadWarnings", string.Join(Environment.NewLine, _languageWarnings));
        }
        MessageBox.Show(this, message, AppI18n.T("app.menu.language"),
            MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }

    private void RebuildLanguageMenu()
    {
        foreach (var item in _languageMenu.DropDownItems.OfType<ToolStripItem>().ToArray())
            item.Dispose();
        _languageMenu.DropDownItems.Clear();

        var settingsLanguage = Guid.TryParse(_settings.LanguageId, out var savedId) ? savedId : Guid.Empty;
        var catalog = AppI18n.ScanLanguages();
        if (catalog.Languages.Count == 0)
        {
            _languageMenu.DropDownItems.Add(new ToolStripMenuItem(AppI18n.T("app.language.none"))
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
                    AppI18n.T("app.language.fileVersion", language.RecommendedVersion),
            };
            item.Click += (_, _) => OnLanguageSelected(language);
            _languageMenu.DropDownItems.Add(item);
        }
    }

    private void OnLanguageSelected(UnityAssetExplorer.I18n.LanguageInfo language)
    {
        if (Guid.TryParse(_settings.LanguageId, out var current) && current == language.Id) return;
        _settings.LanguageId = language.Id.ToString("D");
        SaveSettings();

        var message = AppI18n.T("app.language.restart");
        switch (language.VersionState)
        {
            case UnityAssetExplorer.I18n.LanguageVersionState.LanguageNewer:
                message = AppI18n.T("app.language.tooNew", language.DisplayName,
                    language.RecommendedVersion, AppI18n.ProductVersion) + Environment.NewLine + Environment.NewLine + message;
                break;
            case UnityAssetExplorer.I18n.LanguageVersionState.LanguageOlder:
                message = AppI18n.T("app.language.tooOld", language.DisplayName,
                    language.RecommendedVersion, AppI18n.ProductVersion) + Environment.NewLine + Environment.NewLine + message;
                break;
        }
        MessageBox.Show(this, message, AppI18n.T("app.menu.language"),
            MessageBoxButtons.OK, MessageBoxIcon.Information);
    }
}
