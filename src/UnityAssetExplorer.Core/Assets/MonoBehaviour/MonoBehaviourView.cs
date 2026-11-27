using System.Text.Encodings.Web;
using System.Text.Json;
using UnityAssetExplorer.Core.Assets.Common;
using UnityAssetExplorer.Core.Assets.MonoScript;
using UnityAssetExplorer.Core.Diagnostics;
using UnityAssetExplorer.Core.Formats.SerializedFile;
using UnityAssetExplorer.Core.Formats.TypeTree;
using UnityAssetExplorer.Core.IO;
using UnityAssetExplorer.Core.IO.Buffers;
using UnityAssetExplorer.Core.Plugins;
using UnityAssetExplorer.Core.Session;

namespace UnityAssetExplorer.Core.Assets.MonoBehaviour;

/// <summary>
/// A <c>MonoBehaviour</c> body: the four base fields plus a lazy handle to the rest of the object.
/// The script fields are read with the object's own TypeTree when present, otherwise with a layout
/// synthesized from the managed assemblies. Raw bytes stay available in both cases.
/// </summary>
public sealed class MonoBehaviourView
{
    private MonoBehaviourView(
        IRandomAccessSource source,
        ByteOrder order,
        UnityVersion version,
        uint fileVersion,
        string name,
        PPtr gameObject,
        bool enabled,
        PPtr script,
        long payloadOffset,
        TypeTree? layout)
    {
        Source = source;
        Order = order;
        Version = version;
        FileVersion = fileVersion;
        Name = name;
        GameObject = gameObject;
        Enabled = enabled;
        Script = script;
        PayloadOffset = payloadOffset;
        Layout = layout;
    }

    public string Name { get; }

    public PPtr GameObject { get; }

    public bool Enabled { get; }

    public PPtr Script { get; }

    /// <summary>Offset of the first script-declared field, after <c>m_Name</c>.</summary>
    public long PayloadOffset { get; }

    /// <summary>The object's serialized TypeTree, or <see langword="null"/> when the build omitted it.</summary>
    public TypeTree? Layout { get; }

    /// <summary>Base-field name only, for a browser row; no script fields or assemblies are read.</summary>
    public static string ReadName(AssetEntry entry, CancellationToken cancellationToken = default)
    {
        if (entry.ClassId != (int)ClassId.MonoBehaviour) throw new InvalidDataException("Name source is not a MonoBehaviour.");
        using var source = entry.Open();
        var header = entry.File.Index.Header;
        var cursor = new SourceCursor(source, 0, source.Length,
            header.Endianess == 0 ? ByteOrder.LittleEndian : ByteOrder.BigEndian,
            bufferSize: (int)Math.Min(source.Length, 128), cancellationToken: cancellationToken);
        SerializedObjectHeader.SkipEditorExtension(cursor, header.Version, entry.File.TargetPlatform);
        var pointerSize = header.Version >= 14 ? 12 : 8;
        cursor.Skip(pointerSize + 1);
        cursor.Align(4);
        cursor.Skip(pointerSize);
        return cursor.ReadAlignedString();
    }

    internal IRandomAccessSource Source { get; }

    internal ByteOrder Order { get; }

    internal UnityVersion Version { get; }

    internal uint FileVersion { get; }

    public static MonoBehaviourView Read(AssetEntry entry, CancellationToken cancellationToken = default)
        => AssetReadDispatcher.Read(entry, () => ReadStandard(entry, cancellationToken), cancellationToken);

    public static MonoBehaviourView ReadStandard(AssetEntry entry, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (entry.ClassId != (int)ClassId.MonoBehaviour)
        {
            throw new InvalidDataException($"Object {entry.PathId} is not a MonoBehaviour.");
        }

        var layout = entry.Info.TypeId >= 0 && entry.Info.TypeId < entry.File.Index.Types.Count
            ? entry.File.Index.Types[entry.Info.TypeId].Type
            : null;
        return ReadObject(
            entry.Open(),
            UnityVersion.Parse(entry.File.UnityVersion),
            entry.File.Index.Header.Version,
            entry.File.TargetPlatform,
            entry.File.Index.Header.Endianess != 0,
            layout, cancellationToken);
    }

    /// <summary>Test seam: parses an object payload without a full SerializedFile.</summary>
    internal static MonoBehaviourView ReadObject(
        IRandomAccessSource source,
        UnityVersion version,
        uint fileVersion,
        int targetPlatform,
        bool bigEndian,
        TypeTree? layout,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        var order = bigEndian ? ByteOrder.BigEndian : ByteOrder.LittleEndian;
        var cursor = new SourceCursor(source, 0, source.Length, order, cancellationToken: cancellationToken);
        if (targetPlatform == -2)
        {
            cursor.Skip(4 + 2 * (fileVersion >= 14 ? 12 : 8));
        }

        var gameObject = PPtr.Read(ref cursor, fileVersion);
        var enabled = cursor.ReadByte() != 0;
        cursor.Align(4);
        var script = PPtr.Read(ref cursor, fileVersion);
        var name = cursor.ReadAlignedString();
        return new MonoBehaviourView(source, order, version, fileVersion, name, gameObject, enabled, script, cursor.Position, layout);
    }

    public MonoScriptInfo? ResolveScript(AssetCatalog catalog, AssetFile owner)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(owner);
        if (Script.PathId == 0)
        {
            return null;
        }

        var entry = catalog.Resolve(Script, owner);
        return entry is null ? null : MonoScriptView.Read(entry);
    }

    /// <summary>
    /// Writes the full object (base fields included) as JSON. Throws
    /// <see cref="TypeTreeLayoutMismatchException"/> when the layout does not consume the payload.
    /// </summary>
    public long WriteJson(string path, TypeTree layout,
        Action<string, long>? trace = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(layout);

        using var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16);
        return WriteJson(stream, layout, trace, cancellationToken);
    }

    /// <summary>Writes the same JSON to a caller-owned stream; the stream is not closed.</summary>
    public long WriteJson(Stream stream, TypeTree layout,
        Action<string, long>? trace = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(layout);

        using var writer = new Utf8JsonWriter(stream, new JsonWriterOptions
        {
            Indented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            MaxDepth = int.MaxValue, // CLR-representable depth, not Utf8JsonWriter's default policy cap.
        });
        var consumed = TypeTreeJsonReader.Write(layout, Source, 0, Source.Length, Order, writer, trace, cancellationToken);
        writer.Flush();
        if (consumed != Source.Length)
        {
            throw new TypeTreeLayoutMismatchException(consumed, Source.Length);
        }

        return consumed;
    }

    /// <summary>Streams the serialized object bytes unchanged.</summary>
    public long ExportRaw(string path, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        using var output = File.Create(path);
        Source.CopyTo(output, cancellationToken);
        return output.Length;
    }
}
