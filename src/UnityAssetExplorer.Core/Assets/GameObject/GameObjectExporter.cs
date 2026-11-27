using UnityAssetExplorer.Core.Export;
using UnityAssetExplorer.Core.Session;

namespace UnityAssetExplorer.Core.Assets.GameObject;

/// <summary>
/// Exports the root GameObject of a hierarchy as <c>.glb</c>. Child GameObjects are skipped here:
/// they are part of their root's tree, and writing them again would duplicate the hierarchy.
/// MeshFilter/MeshRenderer components are resolved into geometry and materials when present.
/// </summary>
public sealed class GameObjectExporter : IAssetExporter, IAssetExportPathProvider
{
    public int ClassId => (int)Formats.SerializedFile.ClassId.GameObject;

    public string TypeName => "GameObject";

    public IReadOnlyList<ExportPathClaim> GetExportPaths(AssetExportContext context, AssetEntry entry)
    {
        var name = GameObjectView.ReadName(entry, context.CancellationToken);
        return [new(context.SuggestPath(entry, ".glb", string.IsNullOrWhiteSpace(name) ? null : name))];
    }

    public ExportResult Export(AssetExportContext context, AssetEntry entry)
    {
        context.CancellationToken.ThrowIfCancellationRequested();
        var plan = context.GetHierarchy();
        if (plan.GetFailure(entry) is { } failure)
        {
            return ExportResult.Fail(entry, failure);
        }

        var node = plan.GetRoot(entry);
        if (node is null)
        {
            return ExportResult.Skip(entry, "This GameObject is exported as part of its hierarchy root.");
        }

        using var scene = GltfSceneBuilder.Build(
            context.GetModelResources(), node, plan, cancellationToken: context.CancellationToken);
        var write = context.Write(
            entry,
            ".glb",
            path => GltfHierarchyWriter.Write(path, scene, context.CancellationToken),
            string.IsNullOrWhiteSpace(node.Name) ? null : node.Name);
        return ExportResult.FromWrite(entry, write);
    }
}
