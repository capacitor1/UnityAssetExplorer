namespace UnityAssetExplorer.Map;

public sealed record MapLaunchOptions(
    bool OpenRequested,
    string? OpenPath,
    bool BuildRequested,
    string? BuildRoot,
    string? BuildOutput,
    string? BuildPlugin,
    string? UnityCnKeyId);

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, eventArgs) => ShowUnhandled(eventArgs.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, eventArgs) =>
        {
            if (eventArgs.ExceptionObject is Exception exception) ShowUnhandled(exception);
        };

        var settings = MapSettingsStore.Load();
        var languageId = Guid.TryParse(settings.LanguageId, out var parsedLanguage) ? parsedLanguage : Guid.Empty;
        MapI18n.Initialize(languageId, out var languageExact, out var languageWarnings);
        var launch = ParseArguments(args);
        if (launch is null) return 1;
        Application.Run(new MapMainForm(launch, settings, languageExact, languageWarnings));
        return 0;
    }

    private static MapLaunchOptions? ParseArguments(string[] args)
    {
        var openRequested = false;
        var buildRequested = false;
        string? openPath = null;
        string? buildRoot = null;
        string? buildOutput = null;
        string? buildPlugin = null;
        string? unityCnKeyId = null;
        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--open":
                    openRequested = true;
                    if (i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal))
                        openPath = args[++i];
                    break;
                case "--build":
                    buildRequested = true;
                    if (i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal))
                        buildRoot = args[++i];
                    if (i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal))
                        buildOutput = args[++i];
                    break;
                case "--plugin":
                    if (i + 1 < args.Length) buildPlugin = args[++i];
                    break;
                case "--cnkey":
                    if (i + 1 < args.Length) unityCnKeyId = args[++i];
                    break;
                case "--help":
                case "-h":
                case "/?":
                    MessageBox.Show(
                        MapI18n.T("map.cli.help"),
                        MapI18n.T("map.app.title"), MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return null;
                default:
                    MessageBox.Show(MapI18n.T("map.cli.unknownArgument", args[i]), MapI18n.T("map.app.title"),
                        MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return null;
            }
        }
        return new(openRequested, openPath, buildRequested, buildRoot, buildOutput, buildPlugin, unityCnKeyId);
    }

    private static void ShowUnhandled(Exception exception)
    {
        try
        {
            MessageBox.Show(exception.ToString(), MapI18n.T("common.errorUnexpected"),
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        catch (Exception)
        {
            // The message loop can already be gone.
        }
    }
}
