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

        var launch = ParseArguments(args);
        if (launch is null) return 1;
        Application.Run(new MapMainForm(launch));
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
                        "UnityAssetExplorer Map\n\n" +
                        "  UnityAssetExplorer.Map.exe --open [map.uaemap]\n" +
                        "  UnityAssetExplorer.Map.exe --build [sourceRoot] [map.uaemap] [--plugin id] [--cnkey guid]\n\n" +
                        "Without arguments the Map window opens normally.",
                        "UnityAssetExplorer Map", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return null;
                default:
                    MessageBox.Show($"Unknown argument: {args[i]}", "UnityAssetExplorer Map",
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
            MessageBox.Show(exception.ToString(), "Unexpected error", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        catch (Exception)
        {
            // The message loop can already be gone.
        }
    }
}
