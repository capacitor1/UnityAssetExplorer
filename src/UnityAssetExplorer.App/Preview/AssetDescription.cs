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
        builder.Append(AppI18n.T("app.description.name")).AppendLine(entry.Name);
        builder.Append(AppI18n.T("app.description.type")).Append(entry.TypeName).Append(" (")
            .Append(entry.ClassId.ToString(CultureInfo.InvariantCulture)).AppendLine(")");
        builder.Append(AppI18n.T("app.description.pathId")).AppendLine(entry.PathId.ToString(CultureInfo.InvariantCulture));
        builder.Append(AppI18n.T("app.description.size")).Append(entry.Size.ToString(CultureInfo.InvariantCulture))
            .AppendLine(AppI18n.T("common.bytes"));
        builder.Append(AppI18n.T("app.description.dataOffset")).Append("0x")
            .AppendLine(entry.Info.DataOffset.ToString("X", CultureInfo.InvariantCulture));
        builder.Append(AppI18n.T("app.description.file")).AppendLine(file.DisplayPath);
        if (!string.IsNullOrEmpty(file.ContainerPath))
        {
            builder.Append(AppI18n.T("app.description.container")).AppendLine(file.ContainerPath);
        }

        builder.Append(AppI18n.T("app.description.unity")).Append(file.UnityVersion)
            .Append("  ").Append(AppI18n.T("app.description.target"))
            .AppendLine(file.TargetPlatform.ToString(CultureInfo.InvariantCulture));
        builder.Append(AppI18n.T("app.description.typeTree"))
            .AppendLine(entry.HasTypeTree ? AppI18n.T("common.yes") : AppI18n.T("common.no"));
        return builder.ToString();
    }

    public static string ShortLabel(AssetEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var name = entry.Name;
        return string.IsNullOrEmpty(name)
            ? AppI18n.T("app.description.shortNoName", entry.TypeName, entry.PathId)
            : AppI18n.T("app.description.shortName", entry.TypeName, name);
    }
}
