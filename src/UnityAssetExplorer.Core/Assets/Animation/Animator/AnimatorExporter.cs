using UnityAssetExplorer.Core.Assets.GameObject;
using UnityAssetExplorer.Core.Export;
using UnityAssetExplorer.Core.Session;

namespace UnityAssetExplorer.Core.Assets.Animation.Animator;

public sealed class AnimatorExporter : IAssetExporter, IAssetExportPathProvider
{
    public int ClassId => (int)Formats.SerializedFile.ClassId.Animator;
    public string TypeName => "Animator";

    public IReadOnlyList<ExportPathClaim> GetExportPaths(AssetExportContext context, AssetEntry entry)
    {
        var view = AnimatorView.Read(entry, context.CancellationToken);
        var owner = context.Resolve(view.GameObject, entry.File)
            ?? throw new InvalidDataException("Animator's GameObject is unavailable.");
        var name = GameObjectView.ReadName(owner, context.CancellationToken);
        var assetName = string.IsNullOrWhiteSpace(name) ? null : name;
        var extension = context.Options.AnimatorExportFormat == AnimatorExportFormat.FbxBinary ? ".fbx" : ".glb";
        if (context.Options.AnimatorExportFormat != AnimatorExportFormat.FbxBinary &&
            context.Options.ModelTextureStorage == ModelTextureStorage.Embedded)
            return [new(context.SuggestPath(entry, extension, assetName))];
        var modelName = AssetExportContext.SuggestAssetName(entry, extension, assetName);
        return [new(ExportPathPolicy.Combine(context.Options.OutputDirectory,
            Path.Combine(context.SuggestDirectory(entry), modelName)), IsDirectory: true)];
    }
    public ExportResult Export(AssetExportContext context, AssetEntry entry)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(entry);

        var plan = context.GetAnimations();
        var node = plan.GetNode(entry);
        var resources = context.GetModelResources();
        using var scene = AnimatorModelBuilder.Build(entry, plan, context.Options,
            resources, context.CancellationToken);
        var assetName = string.IsNullOrWhiteSpace(node.Name) ? null : node.Name;
        if (context.Options.AnimatorExportFormat == AnimatorExportFormat.FbxBinary)
        {
            return ExportResult.FromWrite(entry, WriteFbx(context, resources, entry, scene, assetName));
        }

        var result = context.Options.ModelTextureStorage switch
        {
            ModelTextureStorage.External => WriteExternal(context, resources, entry, scene, assetName),
            ModelTextureStorage.Embedded => context.Write(entry, ".glb",
                path => GltfHierarchyWriter.Write(path, scene, GltfWriteOptions.Embedded, context.CancellationToken),
                assetName),
            _ => throw new InvalidDataException(
                $"Unknown model texture storage '{context.Options.ModelTextureStorage}'."),
        };
        return ExportResult.FromWrite(entry, result);
    }

    private static ExportWriteResult WriteFbx(AssetExportContext context, ModelExportResources resources,
        AssetEntry entry, GltfScene scene, string? assetName)
    {
        var exporter = context.Options.FbxExporter
            ?? throw new NotSupportedException("FBX export was selected but no FBX backend is registered.");
        if (!exporter.IsAvailable)
            throw new NotSupportedException(exporter.UnavailableReason
                ?? "FBX export backend is unavailable.");

        context.WaitForPublication();

        var directory = context.SuggestDirectory(entry);
        var modelName = AssetExportContext.SuggestAssetName(entry, ".fbx", assetName);
        var modelRelative = Path.Combine(directory, modelName, modelName + ".fbx");
        var texturesRelative = Path.Combine(directory, modelName, AnimatorModelWriter.TextureDirectoryName);
        var texturesAbsolute = ExportPathPolicy.Combine(context.Options.OutputDirectory, texturesRelative);
        using var fbxModel = AnimatorFbxBuilder.Build(scene,
            image => resources.PublishExternalImage(texturesAbsolute, image,
                () => AnimatorModelWriter.WriteExternalImage(context.Writer, texturesAbsolute, image,
                    context.CancellationToken)), context.CancellationToken);

        return context.WriteRelative(entry, modelRelative, path =>
            exporter.Export(path, fbxModel, context.CancellationToken));
    }

    private static ExportWriteResult WriteExternal(AssetExportContext context, ModelExportResources resources,
        AssetEntry entry, GltfScene scene, string? assetName)
    {
        // Do not let a later colliding model initialize a shared image URI Lazy while waiting
        // for an earlier model that needs that same Lazy. Preparation above remains parallel.
        context.WaitForPublication();
        var directory = context.SuggestDirectory(entry);
        var modelName = AssetExportContext.SuggestAssetName(entry, ".glb", assetName);
        var modelRelative = Path.Combine(directory, modelName, modelName + ".glb");
        var texturesRelative = Path.Combine(directory, modelName, AnimatorModelWriter.TextureDirectoryName);
        var texturesAbsolute = ExportPathPolicy.Combine(context.Options.OutputDirectory, texturesRelative);
        var writeOptions = new GltfWriteOptions
        {
            TextureStorage = ModelTextureStorage.External,
            ExternalImageUri = image => resources.PublishExternalImage(texturesAbsolute, image,
                () => AnimatorModelWriter.WriteExternalImage(
                    context.Writer, texturesAbsolute, image, context.CancellationToken)),
        };
        return context.WriteRelative(entry, modelRelative,
            path => GltfHierarchyWriter.Write(path, scene, writeOptions, context.CancellationToken));
    }
}
