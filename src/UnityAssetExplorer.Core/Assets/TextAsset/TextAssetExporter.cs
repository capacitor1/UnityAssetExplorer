using System.Text;
using UnityAssetExplorer.Core.Export;
using UnityAssetExplorer.Core.Formats.SerializedFile;
using UnityAssetExplorer.Core.Session;

namespace UnityAssetExplorer.Core.Assets.TextAsset;

/// <summary>
/// Exports a TextAsset's script bytes unchanged. With
/// <see cref="ExportOptions.RestoreTextAssetExtension"/> the file extension is repaired, because
/// most text assets either have no extension or carry a misleading one.
/// </summary>
public sealed class TextAssetExporter : IAssetExporter, IAssetExportPathProvider
{
    /// <summary>
    /// Extensions that do not describe the content. They are replaced by a content sniff when one
    /// recognizes the payload.
    /// </summary>
    private static readonly HashSet<string> GenericExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        string.Empty, ".txt", ".text", ".bytes", ".bin", ".dat", ".data", ".asset", ".assets",
    };

    public int ClassId => (int)Formats.SerializedFile.ClassId.TextAsset;

    public string TypeName => "TextAsset";

    public IReadOnlyList<ExportPathClaim> GetExportPaths(AssetExportContext context, AssetEntry entry)
    {
        var view = TextAssetView.Read(entry, context.CancellationToken);
        var extension = context.Options.RestoreTextAssetExtension ? ResolveExtension(context, entry, view) : ".txt";
        return [new(context.SuggestPath(entry, extension))];
    }

    public ExportResult Export(AssetExportContext context, AssetEntry entry)
    {
        var view = TextAssetView.Read(entry, context.CancellationToken);
        var extension = context.Options.RestoreTextAssetExtension
            ? ResolveExtension(context, entry, view)
            : ".txt";

        var write = context.Write(entry, extension, path => view.Export(path));
        return ExportResult.FromWrite(entry, write);
    }

    private static string ResolveExtension(AssetExportContext context, AssetEntry entry, TextAssetView view)
    {
        var containerExtension = ContainerExtension(context, entry);
        var nameExtension = Path.GetExtension(view.Name);

        if (IsSpecific(containerExtension))
        {
            return containerExtension;
        }

        if (IsSpecific(nameExtension))
        {
            return nameExtension;
        }

        var sniffed = Sniff(view);
        if (sniffed is not null)
        {
            return sniffed;
        }

        if (containerExtension.Length > 0)
        {
            return containerExtension;
        }

        if (nameExtension.Length > 0)
        {
            return nameExtension;
        }

        return ".txt";
    }

    private static string ContainerExtension(AssetExportContext context, AssetEntry entry)
    {
        var container = context.Catalog.GetContainerPath(entry) ?? entry.File.ContainerPath;
        if (string.IsNullOrWhiteSpace(container))
        {
            return string.Empty;
        }

        var normalized = container.Replace('\\', '/');
        var lastSlash = normalized.LastIndexOf('/');
        var leaf = lastSlash < 0 ? normalized : normalized[(lastSlash + 1)..];
        return Path.GetExtension(leaf);
    }

    private static bool IsSpecific(string extension)
        => extension.Length > 0 && !GenericExtensions.Contains(extension);

    private static string? Sniff(TextAssetView view)
    {
        Span<byte> buffer = stackalloc byte[512];
        var count = view.ReadPrefix(buffer);
        if (count == 0)
        {
            return null;
        }

        var span = buffer[..count];

        // UTF-8 BOM.
        if (span.Length >= 3 && span[0] == 0xEF && span[1] == 0xBB && span[2] == 0xBF)
        {
            span = span[3..];
        }

        var start = 0;
        while (start < span.Length && span[start] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n')
        {
            start++;
        }

        span = span[start..];
        if (span.Length == 0)
        {
            return null;
        }

        if (span[0] is (byte)'{' or (byte)'[')
        {
            return ".json";
        }

        if (span[0] == (byte)'<')
        {
            var text = Encoding.UTF8.GetString(span[..Math.Min(span.Length, 64)]);
            if (text.StartsWith("<html", StringComparison.OrdinalIgnoreCase) ||
                text.StartsWith("<!doctype html", StringComparison.OrdinalIgnoreCase))
            {
                return ".html";
            }

            return ".xml";
        }

        if (span.StartsWith("---"u8) || span.StartsWith("%YAML"u8))
        {
            return ".yaml";
        }

        if (span.StartsWith("# "u8))
        {
            return ".md";
        }

        return null;
    }
}
