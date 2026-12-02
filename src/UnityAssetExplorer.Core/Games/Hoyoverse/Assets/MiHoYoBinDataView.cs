// MiHoYoBinData length + payload semantics: AnimeStudio/Classes/MiHoYoBinData.cs (MIT), corrected for current plaintext data.
using UnityAssetExplorer.Core.IO;
using UnityAssetExplorer.Core.IO.Buffers;
using UnityAssetExplorer.Core.Session;

namespace UnityAssetExplorer.Core.Games.Hoyoverse.Assets;

/// <summary>Current GI binary payload. The asset is not NamedObject/TextAsset and has no payload XOR step.</summary>
public sealed class MiHoYoBinDataView
{
    private MiHoYoBinDataView(IRandomAccessSource payload, int declaredLength, int padding)
    { Payload = payload; DeclaredLength = declaredLength; PaddingLength = padding; }
    public IRandomAccessSource Payload { get; }
    public int DeclaredLength { get; }
    public int PaddingLength { get; }

    public static MiHoYoBinDataView Read(AssetEntry entry, CancellationToken cancellationToken = default)
    {
        if (entry.ClassId != 1208) throw new InvalidDataException($"Object {entry.PathId} is not MiHoYoBinData.");
        var source = entry.Open();
        var cursor = new SourceCursor(source, 0, source.Length,
            entry.File.Index.Header.Endianess == 0 ? ByteOrder.LittleEndian : ByteOrder.BigEndian,
            cancellationToken: cancellationToken);
        if (entry.File.TargetPlatform == -2) cursor.Skip(4); // Object, not EditorExtension or NamedObject.
        var length = cursor.ReadCount();
        var payload = cursor.ReadSlice(length);
        var padding = cursor.Remaining;
        // Unity pads the object to a 4-byte boundary; the required padding is derived from the
        // consumed prefix, not from the object's own (already padded) length.
        var required = (int)((-cursor.Position) & 3);
        if (padding != 0 && padding != required)
            throw new InvalidDataException($"MiHoYoBinData {entry.PathId} has unexplained trailing bytes; refusing an inferred payload length.");
        return new(payload, length, (int)padding);
    }
}

