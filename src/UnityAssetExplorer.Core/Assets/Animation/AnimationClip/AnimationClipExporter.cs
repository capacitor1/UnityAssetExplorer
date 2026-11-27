using UnityAssetExplorer.Core.Export;
using UnityAssetExplorer.Core.Session;
using UnityAssetExplorer.Core.Diagnostics;

namespace UnityAssetExplorer.Core.Assets.Animation.AnimationClip;

/// <summary>Independent .anim export is never suppressed by an Animator binding operation.</summary>
public sealed class AnimationClipExporter : IAssetExporter, IAssetExportPathProvider
{
    public int ClassId => (int)Formats.SerializedFile.ClassId.AnimationClip;
    public string TypeName => "AnimationClip";

    public IReadOnlyList<ExportPathClaim> GetExportPaths(AssetExportContext context, AssetEntry entry)
        => [new(context.SuggestPath(entry, ".anim", entry.File.Index.ReadObjectName(entry.Info, context.CancellationToken)))];
    public ExportResult Export(AssetExportContext context, AssetEntry entry)
    {
        try
        {
            var clip = context.GetModelResources().Clip(entry);
            if (clip.HasPreservedSerializedMetadata) AnimationClipOpaqueYamlWriter.Report(context.Diagnostics, entry);
            var result = context.Write(entry, ".anim", path =>
            {
                using var output = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16);
                Core.IO.SourceExtensions.CopyTo(clip.Yaml, output, context.CancellationToken);
            }, clip.Name);
            return ExportResult.FromWrite(entry, result);
        }
        catch (NotSupportedException exception)
        {
            context.Diagnostics.Add(new(DiagnosticSeverity.Error, exception.Message, entry.File.DisplayPath, entry.Info.DataOffset, entry.PathId, exception));
            throw;
        }
    }
}
