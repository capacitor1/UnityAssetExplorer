using System.Buffers;
using System.Buffers.Binary;
using System.Numerics;
using UnityAssetExplorer.Core.Assets.Animation.AnimationClip;
using UnityAssetExplorer.Core.Diagnostics;
using UnityAssetExplorer.Core.IO;
using UnityAssetExplorer.Core.IO.Buffers;

namespace UnityAssetExplorer.Native.Assets.Animation.Acl;

/// <summary>Validates the actual buffers before the legacy pointer-only ABI. This is not a fuzz-safety claim.</summary>
internal static class AclInputValidator
{
    internal sealed record Input(uint Frames, uint Channels, float Rate, int Values, IReadOnlyList<Track> Tracks, long BulkLength,
        SplitPlan? Split = null);
    internal sealed record Segment(uint Start, uint Samples, uint PoseBits, uint RotationBits, uint TranslationBits, uint Mask);
    internal sealed record Track(long Offset, uint Size, ushort Version, byte Type, uint Count, uint Frames, float Rate,
        uint Hash, uint RuntimeOffset, IReadOnlyList<Segment> Segments);
    /// <summary>Which native ABI decodes each half of a split transform/scalar clip.</summary>
    internal sealed record SplitPlan(bool TransformPresent, bool TransformUsesZzz, bool ScalarPresent, bool ScalarUsesZzz);

    public static Input Validate(AclAnimationData data, AnimationClipStreamingData? streamingData, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(data);
        ct.ThrowIfCancellationRequested();
        if (data.Storage == AclAnimationStorage.SplitTransformScalarTracks)
            return ValidateSplit(data, streamingData, ct);
        if (data.Storage != AclAnimationStorage.TracksAndDatabase)
            throw new NotSupportedException("This ACL backend supports the tracks/database ABI, not inline compressed_clip.");
        using var reader = new Window(data.Tracks, ct);
        var tracks = new List<Track>(); long offset = 0;
        while (offset < reader.Length)
        {
            var track = ValidateTrack(reader, offset, ct); tracks.Add(track);
            offset += track.Size;
            if (offset == reader.Length) break;
            offset = Align(offset, 16); Range(offset, 0, reader.Length, "track alignment");
        }
        // This is the actual legacy export's grammar: optional QVV followed by float1, not a task-size quota.
        if (tracks.Count is < 1 or > 2 || (tracks.Count == 2 && (tracks[0].Type != 12 || tracks[1].Type != 0)))
            throw new NotSupportedException("Legacy DecompressTracks represents one QVV stream followed by one float1 stream.");
        var frames = tracks[0].Frames; var rate = tracks[0].Rate; long channels = 0;
        foreach (var track in tracks)
        {
            if (track.Frames != frames || track.Rate != rate)
                throw new InvalidDataException("ACL concatenated streams have different frame counts/sample rates.");
            // dllmain.cpp calculate_qvvf_size/calculate_float1f_size take uint16_t. Never truncate to that ABI.
            if (track.Count > ushort.MaxValue)
                throw new SystemCapacityException("AnimeStudio.ACL.DB writer track indices/size helpers are UInt16; this input cannot be represented without channel loss.");
            channels = checked(channels + (long)track.Count * (track.Type == 12 ? 10 : 1));
        }
        if (frames == 0 || !float.IsFinite(rate) || rate <= 0 || channels != data.CurveCount)
            throw new InvalidDataException("ACL decoded shape does not match the serialized channel count/rate.");
        var values = checked((long)frames * channels);
        if (frames > int.MaxValue || values > int.MaxValue)
            throw new SystemCapacityException("AnimeStudio.ACL.DB output times_count/values_count are signed Int32; the requested complete matrix cannot be represented by that ABI.");
        var bulkLength = ValidateDatabase(data.Database, streamingData, tracks, ct);
        return new(frames, checked((uint)channels), rate, (int)values, tracks.AsReadOnly(), bulkLength);
    }

    private static Input ValidateSplit(AclAnimationData data, AnimationClipStreamingData? streamingData, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var transformPresent = data.Tracks.Length != 0;
        var scalarPresent = data.ScalarTracks is { Length: > 0 };
        if (!transformPresent && !scalarPresent)
            throw new InvalidDataException("Split ACL clip has neither transform nor scalar tracks.");
        var transform = transformPresent ? AclRawTracksValidator.Validate(data.Tracks, ct) : default;
        var scalar = scalarPresent ? AclRawTracksValidator.Validate(data.ScalarTracks!, ct) : default;
        if (transformPresent && transform.Type != 12)
            throw new InvalidDataException("Split ACL transform tracks are not QVVF.");
        if (scalarPresent && scalar.Type != 0)
            throw new InvalidDataException("Split ACL scalar tracks are not float1f.");
        var frames = transformPresent ? transform.Frames : scalar.Frames;
        var rate = transformPresent ? transform.SampleRate : scalar.SampleRate;
        if (frames == 0 || !float.IsFinite(rate) || rate <= 0)
            throw new InvalidDataException("Split ACL tracks have empty/invalid frame or sample-rate metadata.");
        if (transformPresent && scalarPresent &&
            (transform.Frames != frames || scalar.Frames != frames ||
             transform.SampleRate != rate || scalar.SampleRate != rate))
            throw new InvalidDataException("Split ACL transform/scalar tracks use different sampling grids.");
        var channels = checked((ulong)(transformPresent ? transform.Channels : 0) +
            (scalarPresent ? scalar.Channels : 0));
        if (channels != data.CurveCount)
            throw new InvalidDataException("Split ACL channel sum does not match the serialized curve count.");
        var values = checked((ulong)frames * channels);
        if (channels > int.MaxValue || values > int.MaxValue)
            throw new SystemCapacityException("Split ACL decoded channels or values exceed the addressable array limit.");

        var usesDatabase = (transformPresent && transform.HasDatabase) || (scalarPresent && scalar.HasDatabase);
        long bulkLength = 0;
        if (usesDatabase) bulkLength = ValidateSplitDatabase(data.Database, streamingData, ct);
        else if (data.Database.Length != 0)
            throw new InvalidDataException("Split ACL database metadata is present but neither track stream declares a database.");

        return new(frames, checked((uint)channels), rate, (int)values, [], bulkLength,
            new(transformPresent, transformPresent && transform.Version == 100,
                scalarPresent, scalarPresent && scalar.Version == 100));
    }

    private static long ValidateSplitDatabase(IRandomAccessSource database, AnimationClipStreamingData? stream,
        CancellationToken ct)
    {
        using var r = new Window(database, ct);
        Range(0, 64, r.Length, "split database header");
        if (r.U32(0) != r.Length || r.U32(8) != 0xAC11DB01 || r.U16(12) != 100)
            throw new InvalidDataException("Split ACL database tag/version/declared size is invalid.");
        if (Hash(database, 8, r.Length - 8, ct) != r.U32(4))
            throw new InvalidDataException("Split ACL database checksum mismatch.");
        if ((r.U16(14) & 1) != 0)
            throw new NotSupportedException("Split ACL database uses inline bulk; the split decoder requires an external bulk stream.");
        var mediumChunks = r.U32(16);
        var lowChunks = r.U32(20);
        var clips = r.U32(28);
        var clipBase = 8L + r.U32(36);
        var mediumSize = r.U32(40);
        var lowSize = r.U32(44);
        Range(64, ((long)mediumChunks + lowChunks) * 8, r.Length, "split database chunk descriptions");
        Range(clipBase, (long)clips * 8, r.Length, "split database clip metadata");
        var bulk = stream?.Source ?? throw new FileNotFoundException("Split ACL database external bulk is unavailable.");
        var lowBase = Align(mediumSize, 4);
        if (bulk.Length != lowBase + lowSize)
            throw new InvalidDataException("Split ACL external bulk length is not exact.");
        if (Hash(bulk, 0, mediumSize, ct) != r.U32(56) || Hash(bulk, lowBase, lowSize, ct) != r.U32(60))
            throw new InvalidDataException("Split ACL database bulk checksum mismatch.");
        ValidateSplitChunks(r, bulk, 0, mediumSize, mediumChunks, 64, ct);
        ValidateSplitChunks(r, bulk, lowBase, lowSize, lowChunks, 64 + mediumChunks * 8L, ct);
        return bulk.Length;
    }

    private static void ValidateSplitChunks(Window db, IRandomAccessSource bulk, long bulkBase, uint bulkSize,
        uint chunks, long descriptions, CancellationToken ct)
    {
        if (bulkSize == 0) { if (chunks != 0) throw new InvalidDataException("Split ACL database has chunks without bulk data."); return; }
        using var r = new Window(bulk.Slice(bulkBase, bulkSize), ct);
        for (uint chunk = 0; chunk < chunks; chunk++)
        {
            ct.ThrowIfCancellationRequested();
            var size = db.U32(descriptions + chunk * 8L);
            var offset = (long)db.U32(descriptions + chunk * 8L + 4);
            Range(offset, size, r.Length, "split bulk chunk");
            Range(offset, 12, r.Length, "split bulk chunk header");
            var n = r.U32(offset + 8);
            if (r.U32(offset) != chunk || r.U32(offset + 4) != size)
                throw new InvalidDataException("Split ACL bulk chunk header/description mismatch.");
            Range(12, (long)n * 20, size, "split bulk chunk segment table");
            for (uint i = 0; i < n; i++)
            {
                var p = offset + 12 + i * 20L;
                var bits = r.U32(p + 8);
                if (bits < offset + 12 + (long)n * 20 || bits > offset + size)
                    throw new InvalidDataException("Split ACL bulk segment data points outside its chunk.");
            }
        }
    }

    private static Track ValidateTrack(Window all, long offset, CancellationToken ct)
    {
        Range(offset, 32, all.Length, "tracks header"); var size = all.U32(offset);
        Range(offset, size, all.Length, "tracks declared size");
        if (size < 32 || all.U32(offset + 8) != 0xAC11AC11 || all.U8(offset + 14) != 0)
            throw new InvalidDataException("Invalid ACL tracks size/tag/algorithm.");
        var version = all.U16(offset + 12); var type = all.U8(offset + 15);
        if (!((type == 12 && version == 8) || (type == 0 && version == 100)))
            throw new NotSupportedException($"ACL backend has not validated version {version}/track type {type}.");
        var count = all.U32(offset + 16); var frames = all.U32(offset + 20); var rate = all.F32(offset + 24);
        var flags = all.U32(offset + 28); var hash = all.U32(offset + 4);
        if (Hash(all.Source, offset + 8, size - 8, ct) != hash) throw new InvalidDataException("ACL tracks checksum mismatch.");
        using var r = new Window(all.Source.Slice(offset, size), ct);
        var scalar = type == 0; var headerSize = scalar ? 28 : 52; Range(32, headerSize, size, "track-specific header");
        var segments = r.U32(scalar ? 36 : 32); var animatedPadded = r.U32(scalar ? 32 : 36);
        var segPointer = r.U32(scalar ? 40 : 68); var typePointer = r.U32(scalar ? 44 : 72);
        var dbPointer = r.U32(scalar ? 48 : 64); var constantPointer = r.U32(scalar ? 52 : 76);
        var rangePointer = r.U32(scalar ? 56 : 80);
        var hasDb = (flags & 0x100) != 0; var stripped = hasDb || (flags & 0x400) != 0;
        if (!hasDb || (!scalar && (flags & 0x200) == 0))
            throw new NotSupportedException("This validated ACL path requires its database and trivial default transforms.");
        if (segments == 0 || frames == 0 || segments > frames)
            throw new InvalidDataException("ACL segment/frame counts are invalid.");
        var entries = ((long)count + 15) / 16; var typeBase = 32L + typePointer;
        Range(typeBase, entries * 4 * (scalar ? 1 : 3), size, "packed subtrack types");
        var animated = new long[scalar ? 1 : 3]; var constant = new long[animated.Length];
        for (var channelType = 0; channelType < animated.Length; channelType++)
        {
            var wordBase = typeBase + channelType * entries * 4;
            for (var word = 0L; word < entries; word++)
            {
                ct.ThrowIfCancellationRequested();
                var packed = r.U32(wordBase + word * 4);
                for (var bit = 0; bit < 16; bit++)
                {
                    var index = word * 16 + bit;
                    var kind = (packed >> ((15 - bit) * 2)) & 3;
                    if (kind == 3 || (index >= count && kind != 0)) throw new InvalidDataException("Invalid ACL subtrack type/padding.");
                    if (index < count) { animated[channelType] += kind == 2 ? 1 : 0; constant[channelType] += kind == 1 ? 1 : 0; }
                }
            }
        }
        if (scalar)
        {
            if (animatedPadded != animated[0]) throw new InvalidDataException("ACL scalar animated count disagrees with subtrack types.");
        }
        else
        {
            for (var i = 0; i < 3; i++)
                if (r.U32(40 + i * 4) != animated[i] || r.U32(52 + i * 4) != constant[i])
                    throw new InvalidDataException("ACL transform subtrack counts disagree with their types.");
            if (animatedPadded != Align(animated[0], 4) + animated[1] + animated[2])
                throw new InvalidDataException("ACL padded animated count disagrees with its physical rotation group layout.");
            if (((flags >> 4) & 15) != 3 || (flags & 12) != 12 || (flags & 1) == 0)
                throw new NotSupportedException("This ACL adapter currently validates variable QVV tracks with scale.");
        }
        Range(32L + constantPointer, constant.Sum() * (scalar ? 4 : 12), size, "constant values");
        Range(32L + rangePointer, animated.Sum() * (scalar ? 8 : 24), size, "clip ranges");
        Range(32L + dbPointer, 4, size, "database link"); var runtime = r.U32(32L + dbPointer);
        var segSize = stripped ? 20 : 16; var segBase = 32L + segPointer; Range(segBase, (long)segments * segSize, size, "segment headers");
        var startBase = 32L + headerSize;
        if (segments > 1) Range(startBase, ((long)segments + 1) * 4, size, "segment start table");
        var list = new List<Segment>();
        for (uint i = 0; i < segments; i++)
        {
            ct.ThrowIfCancellationRequested();
            var start = segments == 1 ? 0 : r.U32(startBase + i * 4L);
            var end = i + 1 == segments ? frames : r.U32(startBase + (i + 1L) * 4);
            if ((i == 0 && start != 0) || end <= start || end - start > 32 || end > frames)
                throw new InvalidDataException("ACL segment sample range is invalid.");
            var p = segBase + i * (long)segSize; var pose = r.U32(p); var rot = r.U32(p + 4); var trans = r.U32(p + 8);
            var dataBase = 32L + r.U32(p + 12); var mask = stripped ? r.U32(p + 16) : FullMask(end - start);
            if ((mask & ~FullMask(end - start)) != 0) throw new InvalidDataException("ACL stripped sample mask is outside its segment.");
            var formatBytes = (long)animatedPadded;
            var ranges = scalar ? 0 : (segments > 1 ? formatBytes * 6 : 0);
            Range(dataBase, formatBytes, size, "segment formats");
            var rangeBase = Align(dataBase + formatBytes, scalar ? 4 : 2);
            Range(rangeBase, ranges, size, "segment ranges"); var bitsBase = Align(rangeBase + ranges, 4);
            long expected = 0, expectedRot = 0, expectedTrans = 0;
            for (var group = 0; group < animated.Length; group++)
            {
                var begin = scalar || group == 0 ? 0 : Align(animated[0], 4) + (group == 2 ? animated[1] : 0);
                long groupBits = 0;
                for (long a = 0; a < animated[group]; a++)
                {
                    var format = r.U8(dataBase + begin + a);
                    // write_format_per_track_data stores the number of bits, not the compression bit-rate table index.
                    var bits = format;
                    if ((scalar && bits == 0) || bits > 32)
                        throw new InvalidDataException("ACL segment has an invalid bit rate.");
                    groupBits += bits * (scalar ? 1L : 3L);
                }
                expected += groupBits; if (group == 0) expectedRot = groupBits; if (group == 1) expectedTrans = groupBits;
            }
            if (expected != pose || (!scalar && (expectedRot != rot || expectedTrans != trans)))
                throw new InvalidDataException("ACL segment bit stride disagrees with its formats.");
            Range(bitsBase, (checked((long)BitOperations.PopCount(mask) * pose) + 7) / 8, size, "tier-zero sample bits");
            list.Add(new(start, end - start, pose, rot, trans, mask));
        }
        if (segments > 1 && r.U32(startBase + segments * 4L) != uint.MaxValue)
            throw new InvalidDataException("ACL segment start table has an invalid terminator.");
        return new(offset, size, version, type, count, frames, rate, hash, runtime, list.AsReadOnly());
    }

    private static long ValidateDatabase(IRandomAccessSource source, AnimationClipStreamingData? stream,
        List<Track> tracks, CancellationToken ct)
    {
        using var r = new Window(source, ct); Range(0, 64, r.Length, "database header");
        if (r.U32(0) != r.Length || r.U32(8) != 0xAC11DB01 || r.U16(12) != 100)
            throw new InvalidDataException("ACL database tag/version/declared size is invalid.");
        if (Hash(source, 8, r.Length - 8, ct) != r.U32(4)) throw new InvalidDataException("ACL database checksum mismatch.");
        var mediumChunks = r.U32(16); var lowChunks = r.U32(20); var clips = r.U32(28); var segments = r.U32(32);
        var clipBase = 8L + r.U32(36); var mediumSize = r.U32(40); var lowSize = r.U32(44);
        Range(64, ((long)mediumChunks + lowChunks) * 8, r.Length, "database chunk descriptions");
        Range(clipBase, (long)clips * 8, r.Length, "database clip metadata");
        var runtimeSize = checked((long)clips * 8 + (long)segments * 16);
        var bitsetBytes = (((long)mediumChunks + 31) / 32 + ((long)lowChunks + 31) / 32) * 8;
        if (Align(bitsetBytes, 8) + runtimeSize > uint.MaxValue)
            throw new SystemCapacityException("ACL database_context calculates runtime_data_size as UInt32; this declared runtime storage cannot fit that ABI.");
        var layouts = new Dictionary<uint, Track>();
        foreach (var track in tracks)
        {
            Range(track.RuntimeOffset, 8 + track.Segments.Count * 16L, runtimeSize, "track runtime segment link");
            if (!layouts.TryAdd(track.Hash, track)) throw new InvalidDataException("Duplicate ACL track hash in one decoder input.");
        }
        var matched = new HashSet<uint>();
        for (uint i = 0; i < clips; i++)
        {
            ct.ThrowIfCancellationRequested(); var hash = r.U32(clipBase + i * 8L); var off = r.U32(clipBase + i * 8L + 4);
            Range(off, 8, runtimeSize, "database runtime clip link");
            if (layouts.TryGetValue(hash, out var track))
            { if (off != track.RuntimeOffset || !matched.Add(hash)) throw new InvalidDataException("ACL database clip link/hash is inconsistent."); }
            else throw new NotSupportedException("The selected database contains additional clips whose segment schemas are unavailable to this validator.");
        }
        if (matched.Count != tracks.Count) throw new InvalidDataException("ACL tracks are missing from their declared database.");
        var inline = (r.U16(14) & 1) != 0;
        if (inline) throw new NotSupportedException("The reused ACL export requires an external bulk streamer; this adapter has not validated inline bulk relocation.");
        var bulk = stream?.Source ?? throw new FileNotFoundException("ACL database external bulk is unavailable.");
        const long mediumBase = 0;
        var lowBase = Align(mediumSize, 4);
        Range(mediumBase, mediumSize, bulk.Length, "medium bulk"); Range(lowBase, lowSize, bulk.Length, "low bulk");
        if (bulk.Length != lowBase + lowSize) throw new InvalidDataException("ACL external bulk length is not exact.");
        if (Hash(bulk, mediumBase, mediumSize, ct) != r.U32(56) || Hash(bulk, lowBase, lowSize, ct) != r.U32(60))
            throw new InvalidDataException("ACL database bulk checksum mismatch.");
        var masks = tracks.ToDictionary(static t => t.Hash, static t => t.Segments.Select(static s => s.Mask).ToArray());
        ValidateChunks(r, bulk, mediumBase, mediumSize, mediumChunks, 64, layouts, masks, ct);
        ValidateChunks(r, bulk, lowBase, lowSize, lowChunks, 64 + mediumChunks * 8L, layouts, masks, ct);
        foreach (var track in tracks)
            for (var i = 0; i < track.Segments.Count; i++)
                if (masks[track.Hash][i] != FullMask(track.Segments[i].Samples))
                    throw new InvalidDataException("ACL database tiers do not supply every declared segment sample.");
        return bulk.Length;
    }

    private static void ValidateChunks(Window db, IRandomAccessSource source, long bulkBase, uint bulkSize, uint chunks,
        long descriptions, Dictionary<uint, Track> layouts, Dictionary<uint, uint[]> masks, CancellationToken ct)
    {
        using var r = new Window(source.Slice(bulkBase, bulkSize), ct);
        for (uint chunk = 0; chunk < chunks; chunk++)
        {
            ct.ThrowIfCancellationRequested(); var size = db.U32(descriptions + chunk * 8L); var offset = (long)db.U32(descriptions + chunk * 8L + 4);
            Range(offset, size, r.Length, "bulk chunk"); Range(offset, 12, r.Length, "bulk chunk header");
            var n = r.U32(offset + 8);
            if (r.U32(offset) != chunk || r.U32(offset + 4) != size) throw new InvalidDataException("ACL bulk chunk header/description mismatch.");
            Range(12, (long)n * 20, size, "bulk chunk segment table");
            for (uint i = 0; i < n; i++)
            {
                var p = offset + 12 + i * 20L; var hash = r.U32(p); var mask = r.U32(p + 4); var bits = r.U32(p + 8);
                var clipOffset = (long)r.U32(p + 12); var segmentOffset = (long)r.U32(p + 16);
                if (!layouts.TryGetValue(hash, out var track) || clipOffset != track.RuntimeOffset || segmentOffset < clipOffset + 8 ||
                    (segmentOffset - clipOffset - 8) % 16 != 0)
                    throw new InvalidDataException("ACL bulk segment has an invalid runtime clip/segment link.");
                var index = (segmentOffset - clipOffset - 8) / 16;
                if (index >= track.Segments.Count) throw new InvalidDataException("ACL bulk runtime segment index is outside its clip.");
                var segment = track.Segments[(int)index];
                if ((mask & ~FullMask(segment.Samples)) != 0 || (mask & masks[hash][index]) != 0)
                    throw new InvalidDataException("ACL database sample masks overlap or escape their segment.");
                var bytes = (checked((long)BitOperations.PopCount(mask) * segment.PoseBits) + 7) / 8;
                if (bits < offset + 12 + (long)n * 20) throw new InvalidDataException("ACL bulk sample data overlaps its chunk header.");
                Range(bits - offset, bytes, size, "bulk sample bits"); masks[hash][index] |= mask;
            }
        }
    }

    private static uint FullMask(uint count) => count switch
    {
        0 => 0,
        >= 32 => uint.MaxValue,
        _ => uint.MaxValue << (32 - (int)count),
    };
    private static long Align(long value, int alignment) => checked((value + alignment - 1) & ~(alignment - 1L));
    private static void Range(long offset, long length, long available, string field)
    { if (offset < 0 || length < 0 || offset > available || length > available - offset) throw new InvalidDataException($"ACL {field} range {offset}+{length} exceeds {available} bytes."); }
    private static uint Hash(IRandomAccessSource source, long offset, long length, CancellationToken ct)
    {
        Range(offset, length, source.Length, "checksum"); var bytes = ArrayPool<byte>.Shared.Rent(65536); uint hash = 2166136261;
        try { while (length > 0) { ct.ThrowIfCancellationRequested(); var count = (int)Math.Min(length, 65536); source.ReadExactly(offset, bytes.AsSpan(0, count));
            for (var i = 0; i < count; i++) hash = unchecked((hash ^ bytes[i]) * 16777619); offset += count; length -= count; } return hash; }
        finally { ArrayPool<byte>.Shared.Return(bytes); }
    }
    private sealed class Window(IRandomAccessSource source, CancellationToken ct) : IDisposable
    {
        private readonly SourceCursor _cursor = new(source, 0, source.Length, bufferSize: (int)Math.Min(source.Length, 32768), cancellationToken: ct);
        public IRandomAccessSource Source => source; public long Length => source.Length;
        public uint U32(long offset) { _cursor.Position = offset; return _cursor.ReadUInt32(); }
        public ushort U16(long offset) { _cursor.Position = offset; return _cursor.ReadUInt16(); }
        public byte U8(long offset) { _cursor.Position = offset; return _cursor.ReadByte(); }
        public float F32(long offset) { _cursor.Position = offset; return _cursor.ReadSingle(); }
        public void Dispose() { } // Input sources are borrowed, never disposed by validation.
    }
}
