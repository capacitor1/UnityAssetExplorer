using UnityAssetExplorer.Core.Assets.Common.Managed;
using UnityAssetExplorer.Core.Diagnostics;
using UnityAssetExplorer.Core.Preview;
using UnityAssetExplorer.Core.Session;

namespace UnityAssetExplorer.Core.Assets.MonoScript;

/// <summary>
/// Shows the reconstructed C# for a MonoScript when its standard managed assembly is available.
/// Without an assembly (or for IL2CPP/protected builds) it shows the MonoScript identity and an
/// explicit reason instead of pretending a source file exists in the serialized data.
/// </summary>
public sealed class MonoScriptPreview : IAssetPreviewProvider
{
    public int ClassId => (int)Formats.SerializedFile.ClassId.MonoScript;

    public AssetPreview Create(AssetPreviewContext context, AssetEntry entry)
    {
        MonoScriptInfo script;
        try
        {
            script = MonoScriptView.Read(entry);
        }
        catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException or ArgumentException or OverflowException)
        {
            return context.Binary(entry, "Serialized bytes — MonoScript fields could not be read: " + ex.Message);
        }

        ManagedAssemblyCatalog? assemblies = null;
        ManagedSourceResult? source = null;
        try
        {
            assemblies = context.Exports.GetAssemblies(context.CancellationToken);
            if (assemblies is not null && !string.IsNullOrWhiteSpace(script.ClassName))
            {
                source = assemblies.DecompileType(script.AssemblyName, script.FullName, context.CancellationToken);
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or ArgumentException)
        {
            source = ManagedSourceResult.Unavailable(ex.Message);
        }

        if (source is { IsAvailable: true, Source: { } decompiled })
        {
            var assemblyPath = assemblies?.FindAssemblyPath(script.AssemblyName);
            var assembly = assemblyPath is null ? script.AssemblyName : Path.GetFileName(assemblyPath);
            return context.Text(writer =>
            {
                writer.WriteLine($"// MonoScript: {script.FullName}  ({script.AssemblyName})");
                writer.WriteLine($"// Reconstructed by UnityAssetExplorer from '{assembly}' (ILSpy).");
                writer.WriteLine("// This is decompiled IL, not the original source file.");
                writer.WriteLine();
                writer.Write(decompiled);
            }, "MonoScript — decompiled C#");
        }

        var reason = source?.Error;
        if (assemblies is null)
        {
            reason = $"No Managed assembly folder is available for '{script.AssemblyName}'. " +
                     "Set the Managed assembly folder in Options to decompile MonoScript source.";
        }
        else if (string.IsNullOrWhiteSpace(script.ClassName))
        {
            reason = "MonoScript has no class name; there is no managed type to decompile.";
        }
        else if (reason is not null)
        {
            context.Diagnostics.Add(new Diagnostic(DiagnosticSeverity.Warning, reason,
                entry.File.DisplayPath, entry.Info.DataOffset, entry.PathId));
        }

        return context.Text(writer =>
        {
            writer.WriteLine("Name: " + script.Name);
            writer.WriteLine("Class: " + script.FullName);
            writer.WriteLine("Namespace: " + script.Namespace);
            writer.WriteLine("Assembly: " + script.AssemblyName);
            writer.WriteLine("Path ID: " + entry.PathId);
            writer.WriteLine("Size: " + entry.Size + " bytes");
            writer.WriteLine("File: " + entry.File.DisplayPath);
            if (!string.IsNullOrEmpty(entry.File.ContainerPath))
                writer.WriteLine("Container: " + entry.File.ContainerPath);
            writer.WriteLine("Unity: " + entry.File.UnityVersion + "  Target: " + entry.File.TargetPlatform);
            if (!string.IsNullOrWhiteSpace(reason))
            {
                writer.WriteLine();
                writer.WriteLine(reason);
            }
        }, "MonoScript metadata");
    }
}
