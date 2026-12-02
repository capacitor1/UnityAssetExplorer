using UnityAssetExplorer.App.Settings;

namespace UnityAssetExplorer.App;

internal static class Program
{
    [STAThread]
    private static int Main()
    {
        ApplicationConfiguration.Initialize();
        AppI18n.Initialize(Guid.Empty, out _, out _);
        var settings = AppSettingsStore.Load(AppSettingsStore.SettingsPath, out var settingsWarning);
        var languageId = Guid.TryParse(settings.LanguageId, out var parsedLanguage) ? parsedLanguage : Guid.Empty;
        AppI18n.Initialize(languageId, out var languageExact, out var languageWarnings);
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, args) => ShowUnhandled(args.Exception);
        // Control event callbacks and NAudio callbacks run off the WinForms message loop, so they
        // never reach ThreadException. Without these handlers such a failure terminates silently.
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            if (args.ExceptionObject is Exception exception) ShowUnhandled(exception);
        };
        var form = new MainForm(settings, settingsWarning, languageExact, languageWarnings);
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            form.RecordUnobservedTaskException(args.Exception);
            args.SetObserved();
        };
        Application.Run(form);
        return 0;
    }

    private static void ShowUnhandled(Exception exception)
    {
        try
        {
            MessageBox.Show(exception.ToString(), AppI18n.T("app.error.unexpected"),
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        catch (Exception)
        {
            // The message loop can already be gone; the exception has nowhere left to go.
        }
    }
}
