using UnityAssetExplorer.Core.Assets.GameObject;
using UnityAssetExplorer.Core.Export;
using UnityAssetExplorer.Core.IO;

namespace UnityAssetExplorer.Core.Assets.Animation.Animator;

/// <summary>
/// Publishes Animator model images inside that model's own <c>textures</c> directory, retaining
/// the readable Unity texture name. A same-name/different-content collision gets the normal
/// deterministic <c> (n)</c> suffix from <see cref="ExportFileWriter"/>.
/// </summary>
internal static class AnimatorModelWriter
{
    public const string TextureDirectoryName = "textures";

    public static string WriteExternalImage(ExportFileWriter writer, string textureDirectory,
        GltfImage image, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentException.ThrowIfNullOrWhiteSpace(textureDirectory);
        ArgumentNullException.ThrowIfNull(image);
        cancellationToken.ThrowIfCancellationRequested();

        var target = Path.Combine(textureDirectory, TextureFileName(image));
        var result = writer.Write(target,
            path => Copy(image, path, cancellationToken), cancellationToken);
        // ExportFileWriter may return "name (0).png" when the readable name already has different
        // bytes. The GLB must reference the file that was actually published.
        return TextureDirectoryName + "/" + Path.GetFileName(result.Path);
    }

    internal static string TextureFileName(GltfImage image)
    {
        ArgumentNullException.ThrowIfNull(image);
        var name = string.IsNullOrWhiteSpace(image.Name) ? "texture" : image.Name;
        if (name.EndsWith(".png", StringComparison.OrdinalIgnoreCase)) name = name[..^4];
        return ExportPathPolicy.SanitizeSegment(name) + ".png";
    }

    private static void Copy(GltfImage image, string path, CancellationToken cancellationToken)
    {
        using var output = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16);
        if (image.Source is { } source)
        {
            source.CopyTo(output, cancellationToken);
            return;
        }

        using var file = FileSource.Open(image.Path);
        file.CopyTo(output, cancellationToken);
    }
}
