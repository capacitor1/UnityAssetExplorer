using System.Runtime.InteropServices;
using System.Text;
using UnityAssetExplorer.I18n;

namespace UnityAssetExplorer.LangEditor;

internal static class LanguageFileWriter
{
    public static void Save(string path, Guid id, string displayName, Version recommendedVersion,
        IReadOnlyDictionary<string, string> entries)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentException.ThrowIfNullOrWhiteSpace(displayName);
        ArgumentNullException.ThrowIfNull(entries);

        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true))
        {
            writer.Write(LanguageFileFormat.Magic);
            writer.Write(LanguageFileFormat.FormatVersion);
            writer.Write(id.ToByteArray());
            writer.Write(recommendedVersion.Major);
            writer.Write(recommendedVersion.Minor);
            writer.Write(recommendedVersion.Build);
            writer.Write(recommendedVersion.Revision);
            WriteUtf16(writer, displayName, "display name");
            writer.Write(checked((uint)entries.Count));

            foreach (var pair in entries.OrderBy(static pair => pair.Key, StringComparer.Ordinal))
            {
                ValidateKey(pair.Key);
                writer.Write(checked((ushort)pair.Key.Length));
                writer.Write(Encoding.ASCII.GetBytes(pair.Key));
                WriteUtf16(writer, pair.Value ?? string.Empty, "value for '" + pair.Key + "'");
            }
        }

        var fullPath = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
        var temporary = fullPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temporary, stream.ToArray());
            File.Move(temporary, fullPath, overwrite: true);
        }
        catch
        {
            try { if (File.Exists(temporary)) File.Delete(temporary); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            throw;
        }
    }

    public static void ValidateKey(string key)
    {
        if (string.IsNullOrEmpty(key)) throw new InvalidDataException("Language keys cannot be empty.");
        foreach (var character in key)
        {
            if (character > 0x7F)
                throw new InvalidDataException($"Language key '{key}' contains non-ASCII characters.");
        }
        if (key.Length > ushort.MaxValue)
            throw new InvalidDataException($"Language key '{key}' is longer than the ushort length field.");
    }

    private static void WriteUtf16(BinaryWriter writer, string value, string field)
    {
        var bytes = MemoryMarshal.AsBytes(value.AsSpan());
        if (bytes.Length > ushort.MaxValue)
            throw new InvalidDataException($"Language {field} is longer than the ushort byte length field.");
        writer.Write(checked((ushort)bytes.Length));
        writer.Write(bytes);
    }
}
