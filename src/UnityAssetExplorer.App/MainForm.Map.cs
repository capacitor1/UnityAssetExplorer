using System.Diagnostics;

namespace UnityAssetExplorer.App;

public sealed partial class MainForm
{
    private void LaunchMap(IReadOnlyList<string> arguments)
    {
        var executable = FindMapExecutable();
        if (executable is null)
        {
            MessageBox.Show(this,
                "UnityAssetExplorer.Map.exe was not found next to this build.\r\n\r\n" +
                "Build the solution or use publish.ps1, then try again.",
                "Map", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        try
        {
            var start = new ProcessStartInfo
            {
                FileName = executable,
                WorkingDirectory = Path.GetDirectoryName(executable) ?? AppContext.BaseDirectory,
                UseShellExecute = false,
            };
            foreach (var argument in arguments) start.ArgumentList.Add(argument);
            Process.Start(start);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            MessageBox.Show(this, ex.Message, "Map", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private static string? FindMapExecutable()
    {
        var direct = Path.Combine(AppContext.BaseDirectory, "UnityAssetExplorer.Map.exe");
        if (File.Exists(direct)) return direct;

        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "UnityAssetExplorer.slnx")))
            {
#if DEBUG
                const string configuration = "Debug";
#else
                const string configuration = "Release";
#endif
                var candidate = Path.Combine(directory.FullName, "src", "UnityAssetExplorer.Map", "bin",
                    configuration, "net10.0-windows", "UnityAssetExplorer.Map.exe");
                if (File.Exists(candidate)) return candidate;
                break;
            }
            directory = directory.Parent;
        }

        return null;
    }
}
