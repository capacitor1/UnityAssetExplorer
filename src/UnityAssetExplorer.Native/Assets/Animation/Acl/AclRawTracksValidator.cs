using System.Buffers;
using System.Buffers.Binary;
using UnityAssetExplorer.Core.Diagnostics;
using UnityAssetExplorer.Core.IO;

namespace UnityAssetExplorer.Native.Assets.Animation.Acl;

/// <summary>Validates one self-contained ACL compressed_tracks stream before the legacy pointer ABI.</summary>
internal static class AclRawTracksValidator
{
    internal readonly record struct Shape(uint Frames, uint Channels, float SampleRate,
        ushort Version = 0, byte Type = 0, bool HasDatabase = false)
    {
        public int Values => checked((int)((ulong)Frames * Channels));
    }

    internal static Shape Validate(IRandomAccessSource tracks, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(tracks);
        cancellationToken.ThrowIfCancellationRequested();
        if (tracks.Length < 32) throw new InvalidDataException("ACL compressed tracks are shorter than their 32-byte header.");
        Span<byte> header = stackalloc byte[32];
        tracks.ReadExactly(0, header);
        var size = BinaryPrimitives.ReadUInt32LittleEndian(header);
        var hash = BinaryPrimitives.ReadUInt32LittleEndian(header[4..]);
        var tag = BinaryPrimitives.ReadUInt32LittleEndian(header[8..]);
        if (size < 32 || size > tracks.Length)
            throw new InvalidDataException($"ACL compressed tracks declare {size} bytes inside a {tracks.Length}-byte region.");
        if (tag != 0xAC11AC11)
            throw new InvalidDataException($"ACL compressed tracks tag is 0x{tag:X8}.");
        var version = BinaryPrimitives.ReadUInt16LittleEndian(header[12..]);
        var algorithm = header[14];
        var type = header[15];
        if (version is (< 7 or > 10) and not 100)
            throw new NotSupportedException($"ACL compressed tracks version {version} is not supported.");
        if (algorithm != 0)
            throw new NotSupportedException($"ACL compressed tracks algorithm {algorithm} is not supported.");
        if (type is not 0 and not 12)
            throw new NotSupportedException($"ACL compressed track type {type} is not a transform or scalar stream.");
        var trackCount = BinaryPrimitives.ReadUInt32LittleEndian(header[16..]);
        var frames = BinaryPrimitives.ReadUInt32LittleEndian(header[20..]);
        var rate = BinaryPrimitives.ReadSingleLittleEndian(header[24..]);
        var flags = BinaryPrimitives.ReadUInt32LittleEndian(header[28..]);
        if (frames != 0 && (!float.IsFinite(rate) || rate <= 0))
            throw new InvalidDataException("ACL compressed tracks sample rate must be finite and positive.");
        var perTrack = type == 12 ? 10u : 1u;
        var channelCount = checked((ulong)trackCount * perTrack);
        var values = checked((ulong)frames * channelCount);
        if (channelCount > int.MaxValue || values > int.MaxValue)
            throw new SystemCapacityException("ACL decompressed channels or values exceed the addressable array limit.");
        if (ComputeHash(tracks, size, cancellationToken) != hash)
            throw new InvalidDataException("ACL compressed tracks checksum mismatch.");
        return new(frames, (uint)channelCount, rate, version, type, (flags & 0x100) != 0);
    }

    private static uint ComputeHash(IRandomAccessSource source, uint size, CancellationToken cancellationToken)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(65536);
        try
        {
            uint hash = 2166136261;
            long offset = 8;
            var remaining = (long)size - 8;
            while (remaining > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var count = (int)Math.Min(remaining, buffer.Length);
                source.ReadExactly(offset, buffer.AsSpan(0, count));
                for (var i = 0; i < count; i++) hash = unchecked((hash ^ buffer[i]) * 16777619);
                offset += count;
                remaining -= count;
            }
            return hash;
        }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
    }
}
