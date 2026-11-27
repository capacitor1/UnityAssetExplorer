// Header field order: AnimeStudio.ACL/AnimeStudio.ACL.DB/acl/core/impl/compressed_headers.h (MIT).
// This only validates the encoded envelopes; it is not an ACL decoder. See THIRD-PARTY-NOTICES.md.
using UnityAssetExplorer.Core.IO;
using UnityAssetExplorer.Core.IO.Buffers;

namespace UnityAssetExplorer.Core.Assets.Animation.AnimationClip;

internal static class AclAnimationMetadataReader
{
    public static AclAnimationData Read(IRandomAccessSource tracks, uint curveCount,
        IRandomAccessSource database, ulong scalarCount, ByteOrder order, CancellationToken cancellationToken)
    {
        var headers = new List<AclAnimationTrackHeader>();
        var cursor = new SourceCursor(tracks, 0, tracks.Length, order,
            bufferSize: (int)Math.Min(tracks.Length, 4096), cancellationToken: cancellationToken);
        long channels = 0;
        var knownDimensions = true;
        while (cursor.Remaining > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var start = cursor.Position;
            cursor.ValidateCount(1, 32);
            var size = cursor.ReadUInt32();
            var hash = cursor.ReadUInt32();
            if (cursor.ReadUInt32() != 0xAC11AC11)
                throw new InvalidDataException($"ACL track header at 0x{start:X} has an invalid tag.");
            var version = cursor.ReadUInt16();
            var algorithm = cursor.ReadByte();
            var type = cursor.ReadByte();
            var count = cursor.ReadUInt32();
            var samples = cursor.ReadUInt32();
            var rate = cursor.ReadSingle();
            var miscellaneous = cursor.ReadUInt32();
            if (size < 32 || size > tracks.Length - start)
                throw new InvalidDataException($"ACL track size {size} at 0x{start:X} does not fit its encoded region.");
            if (samples > 0 && (!float.IsFinite(rate) || rate <= 0))
                throw new InvalidDataException($"ACL track sample rate at 0x{start:X} must be finite and positive.");
            // The selected container concatenates QVV (ten scalar channels) and float1 tracks.
            // Other types retain their complete bytes but cannot be assigned a fabricated dimension.
            if (type is 0 or 12) channels = checked(channels + (long)count * (type == 12 ? 10 : 1));
            else knownDimensions = false;
            headers.Add(new(start, size, hash, version, algorithm, type, count, samples, rate, miscellaneous));
            cursor.Position = start + size;
            if (cursor.Remaining != 0) cursor.Align(16); // Alignment is relative to the tracks region, not the enclosing object.
        }
        if (knownDimensions && channels != curveCount)
            throw new InvalidDataException($"ACL headers describe {channels} channels; the Clip declares {curveCount}.");
        AclAnimationDatabaseHeader? databaseHeader = null;
        if (database.Length != 0)
        {
            var data = new SourceCursor(database, 0, database.Length, order,
                bufferSize: (int)Math.Min(database.Length, 4096), cancellationToken: cancellationToken);
            data.ValidateCount(1, 64);
            var size = data.ReadUInt32();
            var hash = data.ReadUInt32();
            if (data.ReadUInt32() != 0xAC11DB01)
                throw new InvalidDataException("ACL database has an invalid tag.");
            var version = data.ReadUInt16();
            var miscellaneous = data.ReadUInt16();
            var mediumChunks = data.ReadUInt32();
            var lowChunks = data.ReadUInt32();
            data.Skip(4); // Maximum chunk size.
            var clips = data.ReadUInt32();
            data.Skip(8); // Runtime clip-header storage size and offset.
            var mediumSize = data.ReadUInt32();
            var lowSize = data.ReadUInt32();
            data.Skip(16); // Bulk offsets and hashes are retained in the database source.
            if (size != database.Length)
                throw new InvalidDataException($"ACL database size {size} does not match its {database.Length}-byte region.");
            data.ValidateCount((long)mediumChunks + lowChunks + clips, 8);
            databaseHeader = new(size, hash, version, miscellaneous, mediumChunks, lowChunks, clips, mediumSize, lowSize);
        }
        return new(tracks, curveCount, database, scalarCount, headers.AsReadOnly(), databaseHeader);
    }
}
