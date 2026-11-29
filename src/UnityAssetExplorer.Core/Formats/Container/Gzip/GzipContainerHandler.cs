using System.Buffers;
using System.IO.Compression;
using UnityAssetExplorer.Core.Formats.Container;
using UnityAssetExplorer.Core.Formats.Container.Bundle;
using UnityAssetExplorer.Core.Formats.Detection;
using UnityAssetExplorer.Core.IO;
using UnityAssetExplorer.Core.IO.Cache;

namespace UnityAssetExplorer.Core.Formats.Container.Gzip;

/// <summary>
/// Standard gzip member(s), decompressed once into the session temp cache. The payload is exposed
/// as a single node so the session re-detects it (UnityWebData, UnityFS, SerializedFile, or another
/// gzip layer) instead of interpreting the bytes here. Decompressed data never stays resident.
/// </summary>
public sealed class GzipContainerHandler : IContainerHandler
{
    public string Name => "gzip.standard";

    public bool CanOpen(IRandomAccessSource source) => FileProbe.Detect(source) == FileKind.Gzip;

    public IAssetContainer Open(IRandomAccessSource source, ContainerReadContext context,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(context);

        var key = context.Cache.CreateKey("gzip");
        try
        {
            var length = Decompress(source, context.Cache, key, cancellationToken);
            var payload = context.Cache.OpenSource(key);
            context.Trace(new(Name, source.Name, source.Length, length,
                Detail: "gzip member(s) materialized in the temp cache"));
            return new GzipContainer(payload, source.Length, length);
        }
        catch
        {
            context.Cache.Remove(key);
            throw;
        }
    }

    private static long Decompress(IRandomAccessSource source, TempCache cache, string key,
        CancellationToken cancellationToken)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(1 << 16);
        try
        {
            long length = 0;
            using var input = new SourceReadStream(source, cancellationToken);
            using var gzip = new GZipStream(input, CompressionMode.Decompress);
            using var output = cache.CreateWriteStream(key, cancellationToken: cancellationToken);
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var read = gzip.Read(buffer.AsSpan());
                if (read == 0)
                {
                    return length;
                }

                output.Write(buffer.AsSpan(0, read));
                length = checked(length + read);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private sealed class GzipContainer(IRandomAccessSource payload, long inputLength, long payloadLength)
        : IAssetContainer
    {
        private readonly BundleNode[] _nodes = [new(0, payloadLength, 0, "gzip")];

        public long InputLength => inputLength;

        public IReadOnlyList<BundleNode> Nodes => _nodes;

        public IRandomAccessSource OpenNode(int index)
            => payload.Slice(_nodes[index].Offset, _nodes[index].Size, _nodes[index].Path);

        public void Dispose() => payload.Dispose();
    }
}
