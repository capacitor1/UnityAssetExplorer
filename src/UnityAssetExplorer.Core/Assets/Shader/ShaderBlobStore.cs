using UnityAssetExplorer.Core.Diagnostics;
using UnityAssetExplorer.Core.Formats.Container.Bundle;
using UnityAssetExplorer.Core.IO;
using UnityAssetExplorer.Core.IO.Buffers;
using UnityAssetExplorer.Core.IO.Cache;

namespace UnityAssetExplorer.Core.Assets.Shader;

internal readonly record struct ShaderProgramEntry(int Offset, int Length, int Segment);
internal sealed record ShaderGpuProgram(ShaderGpuProgramType Type, string[] Keywords,
    string[] LocalKeywords, IRandomAccessSource Code);

/// <summary>One shader's decoded segments. Large blobs stream to a contiguous VFS extent.</summary>
internal sealed class ShaderBlobStore : IDisposable
{

    private readonly ShaderView _shader;
    private readonly CancellationToken _cancellationToken;
    private readonly IRandomAccessSource _source;
    private readonly IRandomAccessSource[] _blobs;
    private readonly IRandomAccessSource[][] _segments;
    private readonly ShaderProgramEntry[]?[] _tables;

    internal ShaderBlobStore(ShaderView shader, TempCache cache, CancellationToken cancellationToken)
    {
        _shader = shader;
        _cancellationToken = cancellationToken;
        _segments = new IRandomAccessSource[shader.Platforms.Count][];
        _tables = new ShaderProgramEntry[shader.Platforms.Count][];
        _blobs = new IRandomAccessSource[shader.Platforms.Count];
        for (var i = 0; i < _blobs.Length; i++)
            _blobs[i] = shader.Platforms[i].Blob ?? shader.Blob;
        if (shader.ReadOptions.UncompressedBlob)
        {
            // A raw blob already supports random access; no materialization or cache quota needed.
            _source = shader.Blob.Slice(0, shader.Blob.Length);
            for (var i = 0; i < _segments.Length; i++)
            {
                var segments = shader.Platforms[i].Segments;
                _segments[i] = new IRandomAccessSource[segments.Length];
                for (var j = 0; j < segments.Length; j++)
                    _segments[i][j] = _blobs[i].Slice(segments[j].Offset, segments[j].DecompressedLength);
            }
            return;
        }
        var usesZstd = _shader.StreamingProgramBlobPath is not null &&
            _shader.ReadOptions.StreamingProgramBlobCompression == ShaderProgramBlobCompression.Zstd;
        long total = 0;
        foreach (var platform in shader.Platforms)
            foreach (var segment in platform.Segments)
                total = checked(total + segment.DecompressedLength);

        var key = cache.CreateKey("shader");
        try
        {
            using (var output = cache.CreateWriteStream(key, expectedLength: total, cancellationToken: cancellationToken))
            {
                for (var i = 0; i < shader.Platforms.Count; i++)
                {
                    var dictionary = ResolveDictionary(shader, i);
                    var codec = shader.CompressedProgramCodecs.Count > i
                        ? shader.CompressedProgramCodecs[i]
                        : usesZstd ? ShaderProgramBlobCompression.Zstd : ShaderProgramBlobCompression.Lz4;
                    foreach (var segment in shader.Platforms[i].Segments)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        using var input = _blobs[i].Slice(segment.Offset, segment.CompressedLength);
                        if (codec == ShaderProgramBlobCompression.Zstd)
                            ZstdBlockDecoder.Decompress(input, segment.DecompressedLength, output,
                                ReadDictionary(dictionary), cancellationToken);
                        else
                            Lz4StreamDecoder.Decompress(input, output, segment.DecompressedLength, dictionary, cancellationToken);
                    }
                }
            }
            _source = cache.OpenSource(key);
        }
        catch
        {
            cache.Remove(key);
            throw;
        }

        long offset = 0;
        for (var i = 0; i < _segments.Length; i++)
        {
            var segments = shader.Platforms[i].Segments;
            _segments[i] = new IRandomAccessSource[segments.Length];
            for (var j = 0; j < segments.Length; j++)
            {
                _segments[i][j] = _source.Slice(offset, segments[j].DecompressedLength);
                offset += segments[j].DecompressedLength;
            }
        }
    }

    /// <summary>
    /// Preset dictionary for one platform's program segments: the shader's own compression
    /// metadata wins, then a plugin-declared per-platform table. Empty when neither declares one.
    /// </summary>
    private static IRandomAccessSource? ResolveDictionary(ShaderView shader, int platform)
    {
        if (shader.CompressedProgramDictionaries.Count > platform)
            return shader.CompressedProgramDictionaries[platform];
        return shader.PlatformInfoTables.Count > platform
            ? shader.PlatformInfoTables[platform].CompressDictionary
            : null;
    }

    private static ReadOnlySpan<byte> ReadDictionary(IRandomAccessSource? dictionary)
    {
        if (dictionary is null || dictionary.Length == 0) return default;
        var bytes = new byte[ArrayCapacity.Length(dictionary.Length)];
        dictionary.ReadExactly(0, bytes);
        return bytes;
    }

    /// <summary>
    /// Best-effort opaque read for a RayTracing program whose metadata does not identify a
    /// ShaderCompilerPlatform. Every platform layout is considered, including per-platform blob
    /// layouts. When more than one platform exposes an entry at the same index, all candidates
    /// must have identical code length and fingerprint; otherwise the result is refused rather
    /// than silently preserving bytes from an unrelated platform.
    /// </summary>
    internal bool TryReadUnmappedRayTracing(uint blobIndex, ShaderSubProgramReference reference,
        out ShaderGpuProgram? program)
    {
        ShaderGpuProgram? first = null;
        var firstLength = 0L;
        var firstFingerprint = 0UL;
        for (var platform = 0; platform < _shader.Platforms.Count; platform++)
        {
            try
            {
                var candidate = ReadProgram(platform, blobIndex, 0, reference);
                if (candidate.Type != ShaderGpuProgramType.RayTracing) continue;
                var length = candidate.Code.Length;
                var fingerprint = Fingerprint(candidate.Code);
                if (first is null)
                {
                    first = candidate;
                    firstLength = length;
                    firstFingerprint = fingerprint;
                }
                else if (length != firstLength || fingerprint != firstFingerprint)
                {
                    // Two platforms disagree on the bytes behind the same metadata index. Do not
                    // guess which one belongs to the RayTracing program.
                    program = null;
                    return false;
                }
            }
            catch (Exception ex) when (ex is InvalidDataException or NotSupportedException or
                ArgumentOutOfRangeException or OverflowException or EndOfStreamException)
            {
                // A platform that does not contain this index is expected; keep probing.
            }
        }

        program = first;
        return first is not null;
    }

    private ulong Fingerprint(IRandomAccessSource code)
    {
        const int chunkSize = 4096;
        Span<byte> buffer = stackalloc byte[chunkSize];
        var hash = 0UL;
        for (long offset = 0; offset < code.Length;)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            var count = (int)Math.Min(chunkSize, code.Length - offset);
            code.ReadExactly(offset, buffer[..count]);
            foreach (var value in buffer[..count])
            {
                hash = unchecked(hash * 0x100000001B3) ^ value;
            }

            offset += count;
        }

        return hash;
    }

    internal ShaderGpuProgram ReadProgram(int platformIndex, uint blobIndex, int stage = 0,
        ShaderSubProgramReference? reference = null)
    {
        _cancellationToken.ThrowIfCancellationRequested();
        if (_shader.Platforms[platformIndex].Blob is not null)
        {
            // A plugin-declared per-platform layout stores one compressed LZ4 program record
            // per SubProgram; the metadata blob index is the segment index rather than an entry table offset.
            var segments = _segments[platformIndex];
            if (blobIndex >= segments.Length)
                throw new InvalidDataException(
                    $"Shader '{_shader.Name}' blob index {blobIndex} exceeds {segments.Length} platform programs.");
            var recordCode = ExtractProgramCode(segments[blobIndex]);
            var recordKeywords = ResolveKeywords(reference);
            return new(reference?.ProgramType ?? ShaderGpuProgramType.Unknown, recordKeywords, [], recordCode);
        }
        var entries = _tables[platformIndex] ??= ReadTable(platformIndex);
        if (blobIndex >= entries.Length)
            throw new InvalidDataException($"Shader '{_shader.Name}' blob index {blobIndex} exceeds table length {entries.Length}.");
        var entry = entries[blobIndex];
        var source = _segments[platformIndex][entry.Segment].Slice(entry.Offset, entry.Length);
        var reader = new ShaderReader(source, _shader.Version, _shader.IsBigEndian, _shader.ReadOptions, _cancellationToken);
        var version = reader.Int();
        version = _shader.ReadOptions.GpuProgramVersion ?? version;
        if (_shader.ReadOptions.GpuProgramVersionCeiling is { } ceiling && version > ceiling) version = ceiling;
        var type = (ShaderGpuProgramType)reader.Int();
        reader.Skip(12);
        if (version >= 201608170) reader.Skip(4);
        var keywords = reader.Strings("GPU keywords");
        var local = version is >= 201806140 and < 202012090 ? reader.Strings("local GPU keywords") : [];
        IRandomAccessSource code;
        if (_shader.ReadOptions.HasCombinedStageProgram)
        {
            // The record declares its total code-payload length, then a fixed header followed by
            // fragment and vertex bytecode. Offsets are relative to the payload after keyword arrays.
            var codeLength = reader.Count("GPU program code");
            var codeStart = reader.Position;
            reader.UInt(); // flags (graphics API family)
            var secondOffset = reader.UInt();
            var secondSize = reader.UInt();
            var firstOffset = reader.UInt();
            var firstSize = reader.UInt();
            var offset = stage == 1 ? firstOffset : secondOffset;
            var size = stage == 1 ? firstSize : secondSize;
            SourceGuard.ValidateRange(offset, size, codeLength);
            code = source.Slice(codeStart + offset, size);
        }
        else
        {
            var length = reader.Count("GPU program code");
            code = source.Slice(reader.Position, length);
            reader.Skip(length);
            reader.Align();
        }
        return new(type, keywords, local, code);
    }

    private string[] ResolveKeywords(ShaderSubProgramReference? reference)
    {
        if (reference is null || reference.KeywordIndices.Length == 0) return [];
        var names = _shader.ParsedForm?.KeywordNames ?? [];
        if (names.Length == 0) return [];
        var keywords = new string[reference.KeywordIndices.Length];
        for (var i = 0; i < keywords.Length; i++)
        {
            var index = reference.KeywordIndices[i];
            if (index >= names.Length)
                throw new InvalidDataException($"Shader keyword index {index} exceeds {names.Length}.");
            keywords[i] = names[index];
        }
        return keywords;
    }

    private static IRandomAccessSource ExtractProgramCode(IRandomAccessSource record)
    {
        // Private per-platform code records prepend a small opaque header. DXBC and SPIR-V magic
        // are the two formats exposed by the sample; unknown record shapes stay complete for the text writer.
        var length = (int)Math.Min(record.Length, 64 << 10);
        if (length <= 0) return record;
        var header = new byte[length];
        record.ReadExactly(0, header);
        var dxbc = header.AsSpan().IndexOf("DXBC"u8);
        if (dxbc >= 0) return record.Slice(dxbc, record.Length - dxbc);
        ReadOnlySpan<byte> spirvMagic = [0x03, 0x02, 0x23, 0x07];
        var spirv = header.AsSpan().IndexOf(spirvMagic);
        if (spirv >= 0) return record.Slice(spirv, record.Length - spirv);
        return record;
    }

    private ShaderProgramEntry[] ReadTable(int platformIndex)
    {
        if (_shader.StreamingProgramTableBytes.Count > platformIndex)
            return ReadStreamingTable(_shader.StreamingProgramTableBytes[platformIndex], platformIndex);
        var segments = _segments[platformIndex];
        if (segments.Length == 0) throw new InvalidDataException("Shader platform has no blob segments.");
        var reader = new ShaderReader(segments[0], _shader.Version, _shader.IsBigEndian, _shader.ReadOptions, _cancellationToken);
        var hasSegment = _shader.Version.AtLeast(2019, 3);
        var entries = new ShaderProgramEntry[reader.Count("GPU entry table", hasSegment ? 12 : 8)];
        for (var i = 0; i < entries.Length; i++)
        {
            var offset = reader.Int();
            var length = reader.Int();
            var segment = hasSegment ? reader.Int() : 0;
            if ((uint)segment >= segments.Length)
                throw new InvalidDataException($"Shader GPU entry {i} has invalid segment {segment}.");
            SourceGuard.ValidateRange(offset, length, segments[segment].Length);
            entries[i] = new(offset, length, segment);
        }
        return entries;
    }

    /// <summary>
    /// Reads a per-platform subprogram table stored in the object (streaming program-blob
    /// layout). Entries address the decompressed segment with the same {offset,length,segment}
    /// shape as the blob-resident table.
    /// </summary>
    private ShaderProgramEntry[] ReadStreamingTable(byte[] table, int platformIndex)
    {
        var segments = _segments[platformIndex];
        if (segments.Length == 0) throw new InvalidDataException("Shader platform has no blob segments.");
        var cursor = new ByteCursor(table, _shader.IsBigEndian ? ByteOrder.BigEndian : ByteOrder.LittleEndian);
        var count = cursor.ReadInt32();
        if (count < 0 || count > cursor.Remaining / 12)
            throw new InvalidDataException(
                $"Shader streaming program table declares {count} entries for {cursor.Remaining} bytes.");
        var entries = new ShaderProgramEntry[count];
        for (var i = 0; i < entries.Length; i++)
        {
            var offset = cursor.ReadInt32();
            var length = cursor.ReadInt32();
            var segment = cursor.ReadInt32();
            if ((uint)segment >= segments.Length)
                throw new InvalidDataException($"Shader streaming entry {i} has invalid segment {segment}.");
            SourceGuard.ValidateRange(offset, length, segments[segment].Length);
            entries[i] = new(offset, length, segment);
        }
        return entries;
    }

    public void Dispose() => _source.Dispose();
}

