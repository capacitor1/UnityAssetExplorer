using UnityAssetExplorer.Core.IO;

namespace UnityAssetExplorer.Core.Formats.Container.Bundle;

/// <summary>
/// A game-private storage-block compression selected by a plugin. UnityFS block compression
/// codes 4 and 5 are not portable between games, so the selected capability owns the codes it
/// understands and decodes those blocks itself. Every other code keeps the built-in path.
/// </summary>
public interface IBundlePrivateBlockCodec
{
    string Name { get; }

    /// <summary>Whether the on-disk code (<c>block flags &amp; 0x3F</c>) is handled by this codec.</summary>
    bool Owns(uint compressionCode);

    /// <summary>
    /// Decodes exactly one block. Implementations must write <paramref name="decodedLength"/> bytes
    /// and throw on a malformed token stream. The codec is called sequentially by one bundle open.
    /// </summary>
    void Decode(uint compressionCode, IRandomAccessSource input, Stream output, long decodedLength,
        CancellationToken cancellationToken = default);
}
