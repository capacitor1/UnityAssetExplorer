using System.Runtime.InteropServices;
using UnityAssetExplorer.I18n;

namespace UnityAssetExplorer.LangEditor;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        // With arguments this is a CLI tool and must keep its console for output and exit codes.
        // Keep this branch completely free of WinForms initialization: a CLI invocation must never
        // create a window or leave a GUI process behind.
        if (args.Length > 0)
        {
            try
            {
                return RunCli(args);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or
                ArgumentException or FormatException or OverflowException or NotSupportedException)
            {
                Console.Error.WriteLine("error: " + ex.Message);
                return 1;
            }
        }

        // No arguments: GUI mode. The apphost is a console executable, so Windows creates a
        // console window before Main; detach it before any WinForms type is initialized. This is
        // a dev-tool shell hook only (tools/ is not part of the product native boundary).
        DetachConsole();
        ApplicationConfiguration.Initialize();
        Application.Run(new EditorForm());
        return 0;
    }

    private static int RunCli(string[] args)
    {
        switch (args[0].ToLowerInvariant())
        {
            case "compile":
            {
                if (args.Length != 3) return Usage();
                var source = LanguageTextFile.Load(Path.GetFullPath(args[1]));
                var output = Path.GetFullPath(args[2]);
                LanguageFileWriter.Save(output, source.Id, source.DisplayName, source.RecommendedVersion,
                    source.Entries);
                Console.WriteLine($"compiled {source.Entries.Count} entries into {output}");
                return 0;
            }
            case "decompile":
            {
                if (args.Length != 3) return Usage();
                var file = LanguageFile.Load(Path.GetFullPath(args[1]));
                var entries = new SortedDictionary<string, string>(StringComparer.Ordinal);
                foreach (var key in file.Keys) entries[key] = file.GetValue(key);
                var output = Path.GetFullPath(args[2]);
                LanguageTextFile.Save(output, file.Info.Id, file.Info.DisplayName,
                    file.Info.RecommendedVersion, entries);
                Console.WriteLine($"decompiled {file.EntryCount} entries into {output}");
                return 0;
            }
            default:
                return Usage();
        }
    }

    private static int Usage()
    {
        Console.WriteLine("""
            UnityAssetExplorer language file editor

              LangEditor.exe                         open the GUI
              compile <tsv> <ulang>                  build a binary file from a TSV source
              decompile <ulang> <tsv>                write a TSV source from a binary file
            """);
        return 2;
    }

    private static void DetachConsole()
    {
        if (!OperatingSystem.IsWindows()) return;
        try
        {
            FreeConsole();
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            // A missing kernel32 export must not prevent the editor from opening.
        }
    }

    [DllImport("kernel32.dll", SetLastError = false)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool FreeConsole();
}
