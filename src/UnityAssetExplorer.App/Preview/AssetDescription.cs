using System.Globalization;
using System.Text;
using UnityAssetExplorer.Core.Session;

namespace UnityAssetExplorer.App.Preview;

internal static class AssetDescription
{
    public static string Describe(AssetEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var file = entry.File;
        var builder = new StringBuilder();
        builder.Append("Name: ").AppendLine(entry.Name);
        builder.Append("Type: ").Append(entry.TypeName).Append(" (")
            .Append(entry.ClassId.ToString(CultureInfo.InvariantCulture)).AppendLine(")");
        builder.Append("Path ID: ").AppendLine(entry.PathId.ToString(CultureInfo.InvariantCulture));
        builder.Append("Size: ").Append(entry.Size.ToString(CultureInfo.InvariantCulture)).AppendLine(" bytes");
        builder.Append("Data offset: 0x")
            .AppendLine(entry.Info.DataOffset.ToString("X", CultureInfo.InvariantCulture));
        builder.Append("File: ").AppendLine(file.DisplayPath);
        if (!string.IsNullOrEmpty(file.ContainerPath))
        {
            builder.Append("Container: ").AppendLine(file.ContainerPath);
        }

        builder.Append("Unity: ").Append(file.UnityVersion).Append("  Target: ")
            .AppendLine(file.TargetPlatform.ToString(CultureInfo.InvariantCulture));
        builder.Append("TypeTree: ").AppendLine(entry.HasTypeTree ? "yes" : "no");
        return builder.ToString();
    }

    public static string ShortLabel(AssetEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var name = entry.Name;
        return string.IsNullOrEmpty(name)
            ? $"{entry.TypeName} (pathId={entry.PathId})"
            : $"{entry.TypeName} '{name}'";
    }
}
