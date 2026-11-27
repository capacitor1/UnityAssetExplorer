using UnityAssetExplorer.Core.IO;

namespace UnityAssetExplorer.Core.Formats.Container.Bundle;

/// <summary>Host-supplied decompressor. Never owns the borrowed source/destination or interprets game flags.</summary>
public interface IBundleBlockDecoder
{
    string Name { get; }
    BundleCompression Compression { get; }
    void Decode(IRandomAccessSource input, Stream output, long decodedLength, CancellationToken cancellationToken = default);
}
