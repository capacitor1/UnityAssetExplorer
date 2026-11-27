using UnityAssetExplorer.Core.Assets.Common;
using UnityAssetExplorer.Core.Diagnostics;
using UnityAssetExplorer.Core.Formats.SerializedFile;
using UnityAssetExplorer.Core.IO.Buffers;
using UnityAssetExplorer.Core.Session;

namespace UnityAssetExplorer.Core.Assets.MonoScript;

/// <summary>The script type a MonoBehaviour points at.</summary>
public sealed record MonoScriptInfo(
    string Name,
    string ClassName,
    string Namespace,
    string AssemblyName)
{
    public string FullName => string.IsNullOrEmpty(Namespace) ? ClassName : $"{Namespace}.{ClassName}";
}

/// <summary>
/// A <c>MonoScript</c> body (class 115). Only the type identity is needed; the script's
/// <c>m_PropertiesHash</c> is intentionally skipped because it never affects deserialization.
/// </summary>
public static class MonoScriptView
{
    public static MonoScriptInfo Read(AssetEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (entry.ClassId != (int)ClassId.MonoScript)
        {
            throw new InvalidDataException($"Object {entry.PathId} is not a MonoScript.");
        }

        using var source = entry.Open();
        var order = entry.File.Index.Header.Endianess == 0 ? ByteOrder.LittleEndian : ByteOrder.BigEndian;
        var cursor = new SourceCursor(source, 0, source.Length, order,
            bufferSize: (int)Math.Min(source.Length, 4096));
        var version = Common.UnityVersion.Parse(entry.File.UnityVersion);

        if (entry.File.TargetPlatform == -2)
        {
            cursor.Skip(4 + 2 * (entry.File.Index.Header.Version >= 14 ? 12 : 8));
        }

        var name = cursor.ReadAlignedString();
        if (version.AtLeast(3, 4))
        {
            cursor.Skip(4); // m_ExecutionOrder
        }

        cursor.Skip(version.AtLeast(5, 0) ? 16 : 4); // m_PropertiesHash
        if (version.Major < 3)
        {
            cursor.Skip(cursor.ReadInt32()); // m_PathName
        }

        var className = cursor.ReadAlignedString();
        var @namespace = version.Major >= 3 ? cursor.ReadAlignedString() : string.Empty;
        var assemblyName = cursor.ReadAlignedString();
        return new MonoScriptInfo(name, className, @namespace, assemblyName);
    }
}
