using UnityAssetExplorer.Core.Assets.MonoScript;
using UnityAssetExplorer.Core.Diagnostics;
using UnityAssetExplorer.Core.Formats.TypeTree;
using UnityAssetExplorer.Core.Preview;
using UnityAssetExplorer.Core.Session;

namespace UnityAssetExplorer.Core.Assets.MonoBehaviour;

public sealed class MonoBehaviourPreview : IAssetPreviewProvider
{
    public int ClassId => (int)Formats.SerializedFile.ClassId.MonoBehaviour;
    public AssetPreview Create(AssetPreviewContext context, AssetEntry entry)
    {
        var view = MonoBehaviourView.Read(entry, context.CancellationToken);
        var layout = view.Layout;
        if (layout is null)
        {
            var scriptEntry = context.Catalog.Resolve(view.Script, entry.File);
            var script = scriptEntry is null ? null : MonoScriptView.Read(scriptEntry);
            // Match export: the one user-selected Managed folder; never another inferred assembly source.
            var layouts = scriptEntry is null ? null : context.Exports.GetLayouts(context.CancellationToken);
            var resolution = script is null ? null : layouts?.ResolveLayout(script, view.Version, view.FileVersion,
                entry.File.TargetPlatform, context.CancellationToken);
            layout = resolution?.Layout;
            if (layout is null)
            {
                context.Diagnostics.Add(new(DiagnosticSeverity.Warning,
                    resolution?.Error ?? "No MonoScript/managed layout is available for preview.",
                    entry.File.DisplayPath, entry.Info.DataOffset, entry.PathId));
                return context.Binary(entry, "Serialized bytes — no reliable managed layout.");
            }
        }
        try { return context.Json(stream => view.WriteJson(stream, layout, cancellationToken: context.CancellationToken), "MonoBehaviour fields"); }
        catch (Exception ex) when (ex is TypeTreeLayoutMismatchException or TypeTreeUnsupportedLayoutException or InvalidDataException)
        {
            context.Diagnostics.Add(new(DiagnosticSeverity.Warning,
                ex.Message, entry.File.DisplayPath, entry.Info.DataOffset, entry.PathId, ex));
            return context.Binary(entry, "Serialized bytes — the field layout is unavailable or does not match.");
        }
    }
}
