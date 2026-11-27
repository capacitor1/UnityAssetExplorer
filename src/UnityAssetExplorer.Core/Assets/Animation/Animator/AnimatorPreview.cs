using UnityAssetExplorer.Core.Assets.GameObject;
using UnityAssetExplorer.Core.Preview;
using UnityAssetExplorer.Core.Session;

namespace UnityAssetExplorer.Core.Assets.Animation.Animator;

/// <summary>
/// Static Animator pose preview. Controller/clip binding is deliberately off: previewing one model
/// must not decode every animation, and the option remains an explicit export choice.
/// </summary>
public sealed class AnimatorPreview : IAssetPreviewProvider
{
    public int ClassId => (int)Formats.SerializedFile.ClassId.Animator;

    public AssetPreview Create(AssetPreviewContext context, AssetEntry entry)
    {
        context.CancellationToken.ThrowIfCancellationRequested();
        AnimatorExportPlan plan;
        GltfScene scene;
        try
        {
            plan = context.Exports.GetAnimations();
            var options = context.Exports.Options with
            {
                BindAnimatorAnimationClips = false,
                AnimatorAnimationClips = [],
            };
            scene = AnimatorModelBuilder.Build(entry, plan, options, context.Exports.GetModelResources(),
                context.CancellationToken);
        }
        catch (Exception ex) when (ex is InvalidDataException or NotSupportedException or IOException or
            ArgumentException or OverflowException or FileNotFoundException)
        {
            return context.Text(writer =>
            {
                writer.WriteLine("Animator: " + entry.Name);
                writer.WriteLine("3D preview is unavailable: " + ex.Message);
                writer.WriteLine("Export as GLB/FBX may still be possible depending on the missing hierarchy.");
            }, "Animator metadata");
        }

        if (scene.Meshes.Count == 0 || !scene.Meshes.Any(static mesh => mesh.Primitives.Count > 0))
        {
            return context.Text(writer =>
            {
                writer.WriteLine("Animator: " + entry.Name);
                writer.WriteLine("No renderable mesh was found in the current dependency set.");
                writer.WriteLine("Missing meshes/materials are reported in Diagnostics; this does not corrupt the Animator.");
            }, "Animator metadata");
        }

        context.ReportProgress(new PreviewProgress("Preparing model", 0.1));
        var preview = ModelPreviewBuilder.FromScene(scene, context.Progress, context.Cache, context.CancellationToken);
        return AssetPreview.ModelPreview(preview, $"{entry.Name} · Animator");
    }
}
