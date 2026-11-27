using UnityAssetExplorer.Core.Formats.SerializedFile;
using UnityAssetExplorer.Core.Assets.Common;
using UnityAssetExplorer.Core.IO;

namespace UnityAssetExplorer.Core.Session;

/// <summary>
/// A lightweight catalog row. Object bodies are read lazily through <see cref="Open"/>.
/// </summary>
public sealed class AssetEntry
{
    private string? _name;

    internal AssetEntry(AssetFile file, SerializedObjectInfo info)
    {
        File = file;
        Info = info;
    }

    public AssetFile File { get; }

    public SerializedObjectInfo Info { get; }

    public long PathId => Info.PathId;

    public int ClassId => Info.ClassId;

    public string TypeName => Info.TypeName;

    /// <summary>Explicit per-type layout facts. Does not expose the host's selected game identity.</summary>
    public AssetHints Hints => File.HintsFor(Info);

    public uint Size => Info.Size;

    public string Name => GetName();

    /// <summary>Reads a lightweight name on a worker, allowing cancellation before it is cached.</summary>
    public string GetName(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var name = Volatile.Read(ref _name);
        if (name is null)
        {
            try
            {
                name = File.Index.ReadObjectName(Info, cancellationToken);
            }
            catch (Exception ex) when (ex is InvalidDataException or ArgumentOutOfRangeException or EndOfStreamException)
            { name = string.Empty; }
            catch (Exception ex) when (ex is IOException or OverflowException)
            {
                // Transient I/O or an unrepresentable size must not permanently pin the row to an
                // empty name; the caller can retry this object later.
                return string.Empty;
            }
            name = Interlocked.CompareExchange(ref _name, name, null) ?? name;
        }
        return name;
    }

    public IRandomAccessSource Open() => File.Index.OpenObject(Info);

    internal void SetName(string name) => _name = name;

    /// <summary>True when this object's serialized type carries a TypeTree.</summary>
    public bool HasTypeTree
    {
        get
        {
            var types = File.Index.Types;
            return Info.TypeId >= 0 && Info.TypeId < types.Count && types[Info.TypeId].Type is not null;
        }
    }

    /// <summary>
    /// True when the TypeTree declares <paramref name="fieldName"/>. Useful for version
    /// differences that are not worth hard-coding (for example 2023.2 dropped two Texture fields).
    /// </summary>
    public bool HasTypeField(string fieldName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fieldName);

        // The field set belongs to the file's serialized type, not to this row: cache it there
        // instead of rebuilding one identical set per object.
        return File.GetTypeFieldNames(Info)?.Contains(fieldName) ?? false;
    }

    public override string ToString() => $"{TypeName} '{Name}' (pathId={PathId})";
}
