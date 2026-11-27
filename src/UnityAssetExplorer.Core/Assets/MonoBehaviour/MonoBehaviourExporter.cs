using UnityAssetExplorer.Core.Assets.MonoScript;
using UnityAssetExplorer.Core.Diagnostics;
using UnityAssetExplorer.Core.Export;
using UnityAssetExplorer.Core.Formats.SerializedFile;
using UnityAssetExplorer.Core.Session;

namespace UnityAssetExplorer.Core.Assets.MonoBehaviour;

/// <summary>
/// Exports a MonoBehaviour as JSON when an exact layout is available (the object's TypeTree, or a
/// layout derived from the managed assemblies). When neither can be validated against the payload,
/// the serialized bytes are written unchanged instead: a plausible-looking but wrong JSON is worse
/// than an explicit raw copy.
/// </summary>
public sealed class MonoBehaviourExporter : IAssetExporter, IAssetExportPathProvider
{
    public int ClassId => (int)Formats.SerializedFile.ClassId.MonoBehaviour;

    public string TypeName => "MonoBehaviour";

    public IReadOnlyList<ExportPathClaim> GetExportPaths(AssetExportContext context, AssetEntry entry)
    {
        MonoBehaviourView view;
        try { view = MonoBehaviourView.Read(entry, context.CancellationToken); }
        catch (InvalidDataException) { return [new(context.SuggestPath(entry, ".bytes"))]; }
        string? name = view.Name;
        if (view.Layout is null && string.IsNullOrWhiteSpace(name))
        {
            try { name = view.ResolveScript(context.Catalog, entry.File)?.ClassName; }
            catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException) { name = null; }
        }
        // Whether the exact layout succeeds is known only after writing it. Reserve both
        // normal and raw fallback names without hydrating script fields during planning.
        return [new(context.SuggestPath(entry, ".json", name)), new(context.SuggestPath(entry, ".bytes", name))];
    }

    public ExportResult Export(AssetExportContext context, AssetEntry entry)
    {
        context.CancellationToken.ThrowIfCancellationRequested();
        MonoBehaviourView view;
        try
        {
            view = MonoBehaviourView.Read(entry, context.CancellationToken);
        }
        catch (InvalidDataException ex)
        {
            Warn(context, entry, $"MonoBehaviour base fields could not be read; retaining serialized bytes: {ex.Message}");
            return RawAssetExporter.Write(context, entry, ".bytes");
        }
        MonoScriptInfo? script = null;
        string? name = view.Name;

        var layout = view.Layout;
        var layoutSource = layout is not null ? "TypeTree" : null;
        if (layout is null)
        {
            ManagedLayoutResult resolution;
            try
            {
                var scriptEntry = context.Resolve(view.Script, entry.File);
                script = scriptEntry is null ? null : MonoScriptView.Read(scriptEntry);
                // A failed/missing script-owner assembly must not be silently replaced with a
                // same-named type from an automatically discovered folder. Only the Managed
                // folder explicitly selected by the user is consulted.
                var layouts = scriptEntry is null ? null : context.GetLayouts(context.CancellationToken);
                resolution = script is null
                    ? ManagedLayoutResult.Unavailable($"MonoScript {view.Script} is missing or unreadable.")
                    : layouts?.ResolveLayout(script, view.Version, view.FileVersion, entry.File.TargetPlatform,
                        context.CancellationToken) ?? ManagedLayoutResult.Unavailable(
                        $"No managed assemblies are available for '{script.FullName}' in '{script.AssemblyName}'.");
            }
            catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException)
            {
                resolution = ManagedLayoutResult.Unavailable($"MonoScript could not be read: {ex.Message}");
            }
            layout = resolution.Layout;
            layoutSource = "managed assembly";
            if (string.IsNullOrWhiteSpace(name)) name = script?.ClassName;
            if (layout is null)
                Warn(context, entry, $"MonoBehaviour layout unavailable; retaining serialized bytes: {resolution.Error}");
        }

        if (layout is not null)
        {
            try
            {
                var write = context.Write(
                    entry,
                    ".json",
                    path => view.WriteJson(path, layout,
                        cancellationToken: context.CancellationToken),
                    name);
                return ExportResult.FromWrite(entry, write);
            }
            catch (Exception ex) when (ex is Formats.TypeTree.TypeTreeLayoutMismatchException or InvalidDataException or EndOfStreamException)
            {
                Warn(context, entry, $"MonoBehaviour '{script?.FullName ?? entry.PathId.ToString(System.Globalization.CultureInfo.InvariantCulture)}' " +
                    $"layout from {layoutSource} did not match the payload: {ex.Message}");
            }
            catch (Formats.TypeTree.TypeTreeUnsupportedLayoutException ex)
            {
                Warn(context, entry, $"MonoBehaviour layout from {layoutSource} is unsupported; retaining serialized bytes: {ex.Message}");
            }
        }
        return RawAssetExporter.Write(context, entry, ".bytes", name);
    }

    private static void Warn(AssetExportContext context, AssetEntry entry, string message)
        => context.Diagnostics.Add(new Diagnostic(
            DiagnosticSeverity.Warning,
            message,
            entry.File.DisplayPath,
            entry.Info.DataOffset,
            entry.PathId));
}
