using System.Text;
using UnityAssetExplorer.Core.Assets.Common.Managed;
using UnityAssetExplorer.Core.Diagnostics;
using UnityAssetExplorer.Core.Export;
using UnityAssetExplorer.Core.Session;

namespace UnityAssetExplorer.Core.Assets.MonoScript;

/// <summary>
/// Exports a MonoScript's class as reconstructed C# when its standard managed assembly is
/// available. MonoScript itself only stores the type identity, so the source comes from the
/// assembly's IL; IL2CPP builds and protected assemblies have no supported managed body and fall
/// back to the serialized bytes. No game code is ever executed.
/// </summary>
public sealed class MonoScriptExporter : IAssetExporter, IAssetExportPathProvider
{
    public int ClassId => (int)Formats.SerializedFile.ClassId.MonoScript;

    public string TypeName => "MonoScript";

    public IReadOnlyList<ExportPathClaim> GetExportPaths(AssetExportContext context, AssetEntry entry)
    {
        MonoScriptInfo? script = null;
        try { script = MonoScriptView.Read(entry); }
        catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException or ArgumentException or OverflowException)
        {
            // The payload may still be exportable as raw bytes; export will report the reason.
        }

        var name = script is null ? null : DisplayName(script);
        return
        [
            new(context.SuggestPath(entry, ".cs", name)),
            new(context.SuggestPath(entry, ".bytes", name)),
        ];
    }

    public ExportResult Export(AssetExportContext context, AssetEntry entry)
    {
        context.CancellationToken.ThrowIfCancellationRequested();
        MonoScriptInfo script;
        try
        {
            script = MonoScriptView.Read(entry);
        }
        catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException or ArgumentException or OverflowException)
        {
            Warn(context, entry, $"MonoScript fields could not be read; retaining serialized bytes: {ex.Message}");
            return RawAssetExporter.Write(context, entry, ".bytes");
        }

        var name = DisplayName(script);
        if (string.IsNullOrWhiteSpace(script.ClassName))
        {
            Warn(context, entry, "MonoScript has no class name; retaining serialized bytes.");
            return RawAssetExporter.Write(context, entry, ".bytes", name);
        }

        var assemblies = context.GetAssemblies();
        if (assemblies is null)
        {
            Warn(context, entry,
                $"No Managed assembly folder is available for '{script.AssemblyName}'; retaining serialized bytes.");
            return RawAssetExporter.Write(context, entry, ".bytes", name);
        }

        var source = assemblies.DecompileType(script.AssemblyName, script.FullName, context.CancellationToken);
        if (!source.IsAvailable)
        {
            Warn(context, entry, $"{source.Error} Retaining serialized bytes.");
            return RawAssetExporter.Write(context, entry, ".bytes", name);
        }

        var text = AddProvenance(script, assemblies, source.Source!);
        var write = context.Write(entry, ".cs",
            path => File.WriteAllText(path, text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)), name);
        return ExportResult.FromWrite(entry, write);
    }

    private static string DisplayName(MonoScriptInfo script)
        => string.IsNullOrWhiteSpace(script.Name) ? script.ClassName : script.Name;

    private static string AddProvenance(MonoScriptInfo script, ManagedAssemblyCatalog assemblies, string source)
    {
        var assemblyPath = assemblies.FindAssemblyPath(script.AssemblyName);
        var assembly = assemblyPath is null ? script.AssemblyName : Path.GetFileName(assemblyPath);
        return
            $"// Reconstructed by UnityAssetExplorer from '{assembly}' (ILSpy).\n" +
            "// This is decompiled IL, not the original source file.\n\n" +
            source;
    }

    private static void Warn(AssetExportContext context, AssetEntry entry, string message)
        => context.Diagnostics.Add(new Diagnostic(
            DiagnosticSeverity.Warning,
            message,
            entry.File.DisplayPath,
            entry.Info.DataOffset,
            entry.PathId));
}
