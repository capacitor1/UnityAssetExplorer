using System.Buffers;
using System.Runtime.InteropServices;
using System.Text;
using UnityAssetExplorer.Core.Assets.Animation.AnimationClip;
using UnityAssetExplorer.Core.IO;
using UnityAssetExplorer.Core.Diagnostics;

namespace UnityAssetExplorer.Native.Assets.Animation.Acl;

/// <summary>
/// Run only in a dedicated child process, before any GUI initialization. Handles one request;
/// the host must exit with this return code. Process exit reclaims legacy private context leaks.
/// </summary>
public static class AclWorker
{
    internal static ReadOnlySpan<byte> RequestMagic => "UAEACL01"u8;
    internal static ReadOnlySpan<byte> RawRequestMagic => "UAEACL02"u8;
    internal static ReadOnlySpan<byte> SrRequestMagic => "UAEACL03"u8;
    internal static ReadOnlySpan<byte> SplitRequestMagic => "UAEACL04"u8;
    internal static ReadOnlySpan<byte> MhyRequestMagic => "UAEACL05"u8;
    internal static ReadOnlySpan<byte> ResponseMagic => "UAEACLR1"u8;
    public static int Run(string libraryPath, Stream input, Stream output, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input); ArgumentNullException.ThrowIfNull(output);
        using var reader = new BinaryReader(input, Encoding.UTF8, true);
        using var writer = new BinaryWriter(output, Encoding.UTF8, true);
        var responseStarted = false;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var magic = reader.ReadBytes(8);
            if (magic.AsSpan().SequenceEqual(RawRequestMagic))
                return RunRaw(libraryPath, reader, writer, cancellationToken);
            if (magic.AsSpan().SequenceEqual(SrRequestMagic))
                return RunSr(libraryPath, reader, writer, cancellationToken);
            if (magic.AsSpan().SequenceEqual(MhyRequestMagic))
                return RunMhy(libraryPath, reader, writer, cancellationToken);
            if (magic.AsSpan().SequenceEqual(SplitRequestMagic))
                return RunSplit(libraryPath, reader, writer, cancellationToken);
            if (!magic.AsSpan().SequenceEqual(RequestMagic)) throw new InvalidDataException("Invalid ACL worker request protocol.");
            var channels = reader.ReadUInt32(); var scalar = reader.ReadUInt64();
            var tracksLength = reader.ReadInt64(); var databaseLength = reader.ReadInt64(); var bulkLength = reader.ReadInt64();
            using var tracks = NativeSource.Read(input, tracksLength, cancellationToken);
            using var database = NativeSource.Read(input, databaseLength, cancellationToken);
            using var bulk = NativeSource.Read(input, bulkLength, cancellationToken);
            if (input.ReadByte() != -1) throw new InvalidDataException("ACL request has undeclared trailing input.");
            var data = new AclAnimationData(tracks, channels, database, scalar, [], null);
            var stream = new AnimationClipStreamingData(0, checked((uint)bulkLength), "worker-bulk") { Source = bulk };
            var shape = AclInputValidator.Validate(data, stream, cancellationToken);
            using var library = new AclLegacyLibrary(libraryPath); var decoded = new AclLegacyLibrary.Output();
            try
            {
                library.Decode(tracks.Address, database.Address, bulk.Address, ref decoded);
                cancellationToken.ThrowIfCancellationRequested();
                if (decoded.TimesCount != shape.Frames || decoded.ValuesCount != shape.Values || decoded.Times == 0 || decoded.Values == 0)
                    throw new InvalidDataException("ACL DLL did not return the complete validated frame/channel matrix.");
                writer.Write(ResponseMagic); writer.Write(0); writer.Write(shape.Frames); writer.Write(shape.Channels); writer.Write(shape.Rate);
                responseStarted = true;
                CopyPointer(decoded.Times, (long)decoded.TimesCount * 4, output, cancellationToken);
                CopyPointer(decoded.Values, (long)decoded.ValuesCount * 4, output, cancellationToken);
                output.Flush(); return 0;
            }
            finally { if (decoded.Times != 0 || decoded.Values != 0) library.Release(ref decoded); }
        }
        catch (OperationCanceledException) { return 3; }
        catch (Exception exception) when (exception is IOException or InvalidDataException or ArgumentException or NotSupportedException or
            OverflowException or OutOfMemoryException or InvalidOperationException or System.ComponentModel.Win32Exception or
            BadImageFormatException or DllNotFoundException or EntryPointNotFoundException or UnauthorizedAccessException)
        {
            if (!responseStarted)
            {
                writer.Write(ResponseMagic); writer.Write(1); writer.Write(exception.Message); writer.Flush();
            }
            return 2;
        }
    }

    private static int RunSr(string libraryPath, BinaryReader reader, BinaryWriter writer, CancellationToken cancellationToken)
    {
        var responseStarted = false;
        try
        {
            var length = reader.ReadInt64();
            if (length < 12) throw new InvalidDataException("ACL SR clip is smaller than its header.");
            using var clip = NativeSource.Read(reader.BaseStream, length, cancellationToken);
            if (reader.BaseStream.ReadByte() != -1) throw new InvalidDataException("ACL SR request has undeclared trailing input.");
            var declared = Marshal.ReadInt32(clip.Address);
            if (declared < 12 || declared > length)
                throw new InvalidDataException($"ACL SR header declares {declared} bytes; input has {length}.");
            using var library = new AclSrLegacyLibrary(libraryPath);
            var decoded = new AclSrLegacyLibrary.Output();
            try
            {
                library.Decode(clip.Address, ref decoded);
                cancellationToken.ThrowIfCancellationRequested();
                if (decoded.TimesCount <= 0 || decoded.ValuesCount <= 0 ||
                    decoded.ValuesCount % decoded.TimesCount != 0 || decoded.Times == 0 || decoded.Values == 0)
                    throw new InvalidDataException("ACL SR DLL returned an empty or inconsistent frame/channel matrix.");
                var frames = (uint)decoded.TimesCount;
                var channels = (uint)(decoded.ValuesCount / decoded.TimesCount);
                var rate = 1f;
                if (decoded.TimesCount > 1)
                {
                    var t0 = BitConverter.Int32BitsToSingle(Marshal.ReadInt32(decoded.Times));
                    var t1 = BitConverter.Int32BitsToSingle(Marshal.ReadInt32(decoded.Times, 4));
                    if (float.IsFinite(t0) && float.IsFinite(t1) && t1 > t0) rate = 1f / (t1 - t0);
                }
                if (!float.IsFinite(rate) || rate <= 0) rate = 1f;
                writer.Write(ResponseMagic); writer.Write(0); writer.Write(frames); writer.Write(channels); writer.Write(rate);
                responseStarted = true;
                CopyPointer(decoded.Times, (long)decoded.TimesCount * 4, writer.BaseStream, cancellationToken);
                CopyPointer(decoded.Values, (long)decoded.ValuesCount * 4, writer.BaseStream, cancellationToken);
                writer.Flush();
                return 0;
            }
            finally { if (decoded.Times != 0 || decoded.Values != 0) library.Release(ref decoded); }
        }
        catch (OperationCanceledException) { return 3; }
        catch (Exception exception) when (exception is IOException or InvalidDataException or ArgumentException or NotSupportedException or
            OverflowException or OutOfMemoryException or InvalidOperationException or System.ComponentModel.Win32Exception or
            BadImageFormatException or DllNotFoundException or EntryPointNotFoundException or UnauthorizedAccessException)
        {
            if (!responseStarted)
            {
                writer.Write(ResponseMagic); writer.Write(1); writer.Write(exception.Message); writer.Flush();
            }
            return 2;
        }
    }

    private static int RunMhy(string libraryPath, BinaryReader reader, BinaryWriter writer,
        CancellationToken cancellationToken)
    {
        var responseStarted = false;
        try
        {
            var length = reader.ReadInt64();
            if (length < 12) throw new InvalidDataException("ACL MHY clip is smaller than its header.");
            using var clip = NativeSource.Read(reader.BaseStream, length, cancellationToken);
            if (reader.BaseStream.ReadByte() != -1) throw new InvalidDataException("ACL MHY request has undeclared trailing input.");
            var declared = Marshal.ReadInt32(clip.Address);
            if (declared < 12 || declared > length)
                throw new InvalidDataException($"ACL MHY header declares {declared} bytes; input has {length}.");
            using var library = new AclMhyLegacyLibrary(libraryPath);
            var decoded = new AclMhyLegacyLibrary.Output();
            try
            {
                library.Decode(clip.Address, ref decoded);
                cancellationToken.ThrowIfCancellationRequested();
                if (decoded.TimesCount <= 0 || decoded.ValuesCount <= 0 ||
                    decoded.ValuesCount % decoded.TimesCount != 0 || decoded.Times == 0 || decoded.Values == 0)
                    throw new InvalidDataException("ACL MHY DLL returned an empty or inconsistent frame/channel matrix.");
                var frames = (uint)decoded.TimesCount;
                var channels = (uint)(decoded.ValuesCount / decoded.TimesCount);
                var rate = 1f;
                if (decoded.TimesCount > 1)
                {
                    var t0 = BitConverter.Int32BitsToSingle(Marshal.ReadInt32(decoded.Times));
                    var t1 = BitConverter.Int32BitsToSingle(Marshal.ReadInt32(decoded.Times, 4));
                    if (float.IsFinite(t0) && float.IsFinite(t1) && t1 > t0) rate = 1f / (t1 - t0);
                }
                if (!float.IsFinite(rate) || rate <= 0) rate = 1f;
                writer.Write(ResponseMagic); writer.Write(0); writer.Write(frames); writer.Write(channels); writer.Write(rate);
                responseStarted = true;
                CopyPointer(decoded.Times, (long)decoded.TimesCount * 4, writer.BaseStream, cancellationToken);
                CopyPointer(decoded.Values, (long)decoded.ValuesCount * 4, writer.BaseStream, cancellationToken);
                writer.Flush();
                return 0;
            }
            finally { if (decoded.Times != 0 || decoded.Values != 0) library.Release(ref decoded); }
        }
        catch (OperationCanceledException) { return 3; }
        catch (Exception exception) when (exception is IOException or InvalidDataException or ArgumentException or NotSupportedException or
            OverflowException or OutOfMemoryException or InvalidOperationException or System.ComponentModel.Win32Exception or
            BadImageFormatException or DllNotFoundException or EntryPointNotFoundException or UnauthorizedAccessException)
        {
            if (!responseStarted)
            {
                writer.Write(ResponseMagic); writer.Write(1); writer.Write(exception.Message); writer.Flush();
            }
            return 2;
        }
    }

    private static int RunSplit(string zzzLibraryPath, BinaryReader reader, BinaryWriter writer,
        CancellationToken cancellationToken)
    {
        var responseStarted = false;
        try
        {
            var curveCount = reader.ReadUInt32();
            var transformLength = reader.ReadInt64();
            var scalarLength = reader.ReadInt64();
            var databaseLength = reader.ReadInt64();
            var bulkLength = reader.ReadInt64();
            if (transformLength < 0 || scalarLength < 0 || databaseLength < 0 || bulkLength < 0)
                throw new InvalidDataException("Negative split ACL input length.");
            using var transform = NativeSource.Read(reader.BaseStream, transformLength, cancellationToken);
            using var scalar = NativeSource.Read(reader.BaseStream, scalarLength, cancellationToken);
            using var database = NativeSource.Read(reader.BaseStream, databaseLength, cancellationToken);
            using var bulk = NativeSource.Read(reader.BaseStream, bulkLength, cancellationToken);
            if (reader.BaseStream.ReadByte() != -1)
                throw new InvalidDataException("Split ACL request has undeclared trailing input.");

            var transformPresent = transformLength != 0;
            var scalarPresent = scalarLength != 0;
            if (!transformPresent && !scalarPresent)
                throw new InvalidDataException("Split ACL request has neither transform nor scalar tracks.");
            var transformShape = transformPresent
                ? AclRawTracksValidator.Validate(transform, cancellationToken) : default;
            var scalarShape = scalarPresent
                ? AclRawTracksValidator.Validate(scalar, cancellationToken) : default;
            if (transformPresent && transformShape.Type != 12)
                throw new InvalidDataException("Split ACL transform tracks are not QVVF.");
            if (scalarPresent && scalarShape.Type != 0)
                throw new InvalidDataException("Split ACL scalar tracks are not float1f.");
            var frames = transformPresent ? transformShape.Frames : scalarShape.Frames;
            var rate = transformPresent ? transformShape.SampleRate : scalarShape.SampleRate;
            if (frames == 0 || !float.IsFinite(rate) || rate <= 0)
                throw new InvalidDataException("Split ACL tracks have empty/invalid frame or sample-rate metadata.");
            if (transformPresent && scalarPresent &&
                (transformShape.Frames != frames || scalarShape.Frames != frames ||
                 transformShape.SampleRate != rate || scalarShape.SampleRate != rate))
                throw new InvalidDataException("Split ACL transform/scalar tracks use different sampling grids.");
            var channels = checked((ulong)(transformPresent ? transformShape.Channels : 0) +
                (scalarPresent ? scalarShape.Channels : 0));
            if (channels != curveCount) throw new InvalidDataException("Split ACL channel sum differs from the requested curve count.");

            using var transformOutput = transformPresent
                ? DecodeSplitPart(zzzLibraryPath, transformShape, transform, database, bulk, cancellationToken)
                : null;
            using var scalarOutput = scalarPresent
                ? DecodeSplitPart(zzzLibraryPath, scalarShape, scalar, database, bulk, cancellationToken)
                : null;

            var transformChannels = transformPresent ? checked((int)transformShape.Channels) : 0;
            var scalarChannels = scalarPresent ? checked((int)scalarShape.Channels) : 0;
            if (transformOutput is not null && (transformOutput.TimesCount != frames ||
                transformOutput.ValuesCount != checked((int)((long)frames * transformChannels))))
                throw new InvalidDataException("Split ACL transform DLL returned an incomplete frame/channel matrix.");
            if (scalarOutput is not null && (scalarOutput.TimesCount != frames ||
                scalarOutput.ValuesCount != checked((int)((long)frames * scalarChannels))))
                throw new InvalidDataException("Split ACL scalar DLL returned an incomplete frame/channel matrix.");

            writer.Write(ResponseMagic); writer.Write(0); writer.Write(frames); writer.Write((uint)channels);
            writer.Write(rate);
            responseStarted = true;
            var times = transformOutput?.Times ?? scalarOutput!.Times;
            CopyPointer(times, (long)frames * 4, writer.BaseStream, cancellationToken);
            WriteSplitFrames(writer.BaseStream, transformOutput?.Values ?? 0, transformChannels,
                scalarOutput?.Values ?? 0, scalarChannels, frames, cancellationToken);

            writer.Flush();
            return 0;
        }
        catch (OperationCanceledException) { return 3; }
        catch (Exception exception) when (exception is IOException or InvalidDataException or ArgumentException or NotSupportedException or
            OverflowException or OutOfMemoryException or InvalidOperationException or System.ComponentModel.Win32Exception or
            BadImageFormatException or DllNotFoundException or EntryPointNotFoundException or UnauthorizedAccessException)
        {
            if (!responseStarted)
            {
                writer.Write(ResponseMagic); writer.Write(1); writer.Write(exception.Message); writer.Flush();
            }
            return 2;
        }
    }

    private sealed class DecodedPart : IDisposable
    {
        private readonly AclLegacyLibrary? _stock;
        private AclLegacyLibrary.Output _stockValue;
        private readonly AclZzzLibrary? _zzz;
        private AclZzzLibrary.Output _zzzValue;

        private DecodedPart(AclLegacyLibrary stock, AclLegacyLibrary.Output value)
        {
            _stock = stock; _stockValue = value;
            Times = value.Times; Values = value.Values;
            TimesCount = value.TimesCount; ValuesCount = value.ValuesCount;
        }

        private DecodedPart(AclZzzLibrary zzz, AclZzzLibrary.Output value)
        {
            _zzz = zzz; _zzzValue = value;
            Times = value.Times; Values = value.Values;
            TimesCount = value.TimesCount; ValuesCount = value.ValuesCount;
        }

        public nint Times { get; }
        public nint Values { get; }
        public int TimesCount { get; }
        public int ValuesCount { get; }

        public static DecodedPart FromStock(AclLegacyLibrary library, AclLegacyLibrary.Output value)
            => new(library, value);
        public static DecodedPart FromZzz(AclZzzLibrary library, AclZzzLibrary.Output value)
            => new(library, value);

        public void Dispose()
        {
            if (_stock is not null) { var value = _stockValue; _stock.Release(ref value); _stock.Dispose(); }
            if (_zzz is not null) { var value = _zzzValue; _zzz.Release(ref value); _zzz.Dispose(); }
        }
    }

    private static DecodedPart DecodeSplitPart(string zzzLibraryPath, AclRawTracksValidator.Shape shape,
        NativeSource tracks, NativeSource database, NativeSource bulk, CancellationToken cancellationToken)
    {
        if (shape.Version == 100)
        {
            var library = new AclZzzLibrary(zzzLibraryPath);
            var output = new AclZzzLibrary.Output();
            try
            {
                var transformPointer = shape.Type == 12 ? tracks.Address : 0;
                var transformSize = shape.Type == 12 ? checked((int)tracks.Length) : 0;
                var scalarPointer = shape.Type == 0 ? tracks.Address : 0;
                var scalarSize = shape.Type == 0 ? checked((int)tracks.Length) : 0;
                library.Decode(transformPointer, transformSize, scalarPointer, scalarSize,
                    database.Address, checked((int)database.Length),
                    bulk.Address, checked((int)bulk.Length), ref output);
                cancellationToken.ThrowIfCancellationRequested();
                var error = library.GetLastError();
                if (!string.IsNullOrEmpty(error)) throw new InvalidDataException("ZZZ ACL: " + error);
                if (output.Times == 0 || output.Values == 0)
                    throw new InvalidDataException("ZZZ ACL returned an empty frame/channel matrix.");
                return DecodedPart.FromZzz(library, output);
            }
            catch
            {
                library.Release(ref output);
                library.Dispose();
                throw;
            }
        }

        var dbPath = Path.Combine(Path.GetDirectoryName(zzzLibraryPath)!, "AnimeStudio.ACL.DB.dll");
        var stock = new AclLegacyLibrary(dbPath);
        var stockOutput = new AclLegacyLibrary.Output();
        try
        {
            var databasePointer = shape.HasDatabase ? database.Address : 0;
            var bulkPointer = shape.HasDatabase ? bulk.Address : 0;
            stock.Decode(tracks.Address, databasePointer, bulkPointer, ref stockOutput);
            cancellationToken.ThrowIfCancellationRequested();
            if (stockOutput.Times == 0 || stockOutput.Values == 0)
                throw new InvalidDataException("ACL DLL returned an empty frame/channel matrix.");
            return DecodedPart.FromStock(stock, stockOutput);
        }
        catch
        {
            stock.Release(ref stockOutput);
            stock.Dispose();
            throw;
        }
    }

    private static int RunRaw(string libraryPath, BinaryReader reader, BinaryWriter writer, CancellationToken cancellationToken)
    {
        var responseStarted = false;
        try
        {
            var tracksLength = reader.ReadInt64();
            if (tracksLength < 0) throw new InvalidDataException("Negative ACL raw tracks length.");
            using var tracks = NativeSource.Read(reader.BaseStream, tracksLength, cancellationToken);
            if (reader.BaseStream.ReadByte() != -1) throw new InvalidDataException("ACL raw request has undeclared trailing input.");
            var shape = AclRawTracksValidator.Validate(tracks, cancellationToken);
            using var library = new AclLegacyLibrary(libraryPath);
            var decoded = new AclLegacyLibrary.Output();
            try
            {
                library.Decode(tracks.Address, 0, 0, ref decoded);
                cancellationToken.ThrowIfCancellationRequested();
                if (decoded.TimesCount != shape.Frames || decoded.ValuesCount != shape.Values || decoded.Times == 0 || decoded.Values == 0)
                    throw new InvalidDataException("ACL DLL did not return the complete validated frame/channel matrix.");
                writer.Write(ResponseMagic); writer.Write(0); writer.Write(shape.Frames); writer.Write(shape.Channels); writer.Write(shape.SampleRate);
                responseStarted = true;
                CopyPointer(decoded.Times, (long)decoded.TimesCount * 4, writer.BaseStream, cancellationToken);
                CopyPointer(decoded.Values, (long)decoded.ValuesCount * 4, writer.BaseStream, cancellationToken);
                writer.Flush();
                return 0;
            }
            finally { if (decoded.Times != 0 || decoded.Values != 0) library.Release(ref decoded); }
        }
        catch (OperationCanceledException) { return 3; }
        catch (Exception exception) when (exception is IOException or InvalidDataException or ArgumentException or NotSupportedException or
            OverflowException or OutOfMemoryException or InvalidOperationException or System.ComponentModel.Win32Exception or
            BadImageFormatException or DllNotFoundException or EntryPointNotFoundException or UnauthorizedAccessException)
        {
            if (!responseStarted)
            {
                writer.Write(ResponseMagic); writer.Write(1); writer.Write(exception.Message); writer.Flush();
            }
            return 2;
        }
    }

    private static unsafe void CopyPointer(nint pointer, long length, Stream output, CancellationToken ct)
    {
        for (long offset = 0; offset < length;)
        { ct.ThrowIfCancellationRequested(); var count = (int)Math.Min(65536, length - offset); output.Write(new ReadOnlySpan<byte>((byte*)pointer + offset, count)); offset += count; }
    }

    private static unsafe void WriteSplitFrames(Stream output, nint transform, int transformChannels,
        nint scalar, int scalarChannels, uint frames, CancellationToken ct)
    {
        var totalChannels = checked(transformChannels + scalarChannels);
        if (totalChannels == 0) return;
        var frameBytes = checked((long)totalChannels * 4);
        if (frameBytes > Array.MaxLength)
            throw new SystemCapacityException(
                $"One ACL frame with {totalChannels} channels cannot fit a CLR byte array.");
        var transformBytes = checked((int)((long)transformChannels * 4));
        var scalarBytes = checked((int)((long)scalarChannels * 4));
        // Coalesce per-frame copies into large writes; only the last partial batch is flushed small.
        var framesPerBatch = (int)Math.Max(1, Math.Min(64L * 1024 / frameBytes, frames));
        var buffer = ArrayPool<byte>.Shared.Rent(checked((int)(frameBytes * framesPerBatch)));
        try
        {
            var pending = 0;
            var bufferSpan = buffer.AsSpan();
            for (uint frame = 0; frame < frames; frame++)
            {
                ct.ThrowIfCancellationRequested();
                var frameSpan = bufferSpan.Slice(pending * (int)frameBytes, (int)frameBytes);
                var offset = 0;
                if (transformChannels != 0)
                {
                    new ReadOnlySpan<byte>((byte*)transform + (nint)frame * transformBytes, transformBytes)
                        .CopyTo(frameSpan[offset..]);
                    offset += transformBytes;
                }
                if (scalarChannels != 0)
                {
                    new ReadOnlySpan<byte>((byte*)scalar + (nint)frame * scalarBytes, scalarBytes)
                        .CopyTo(frameSpan[offset..]);
                }
                if (++pending == framesPerBatch)
                {
                    output.Write(bufferSpan[..(pending * (int)frameBytes)]);
                    pending = 0;
                }
            }
            if (pending > 0) output.Write(bufferSpan[..(pending * (int)frameBytes)]);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    // 16-byte alignment and the SIMD decoder's final 15-byte readable tail are ABI requirements, not data quotas.
    private sealed unsafe class NativeSource : IRandomAccessSource
    {
        private byte* _data; public nint Address => (nint)_data;
        public string Name => "ACL worker input"; public long Length { get; }
        private NativeSource(long length)
        {
            if (length < 0) throw new InvalidDataException("Negative ACL worker buffer length.");
            Length = length; _data = (byte*)NativeMemory.AlignedAlloc(checked((nuint)(length + 31)), 16);
            if (_data is null) throw new SystemCapacityException($"Native aligned allocation failed for {length} ACL input bytes."); new Span<byte>(_data + length, 31).Clear();
        }
        public static NativeSource Read(Stream input, long length, CancellationToken ct)
        {
            var result = new NativeSource(length);
            try
            {
                for (long offset = 0; offset < length;)
                { ct.ThrowIfCancellationRequested(); var count = (int)Math.Min(65536, length - offset); var read = input.Read(new Span<byte>(result._data + offset, count));
                  if (read <= 0) throw new EndOfStreamException("ACL worker input was truncated."); offset += read; }
                return result;
            }
            catch { result.Dispose(); throw; }
        }
        public int Read(long offset, Span<byte> destination)
        {
            ObjectDisposedException.ThrowIf(_data is null, this);
            if (offset < 0 || offset > Length) throw new ArgumentOutOfRangeException(nameof(offset));
            var count = (int)Math.Min(destination.Length, Length - offset); new ReadOnlySpan<byte>(_data + offset, count).CopyTo(destination); return count;
        }
        public ValueTask<int> ReadAsync(long offset, Memory<byte> destination, CancellationToken cancellationToken = default)
        { cancellationToken.ThrowIfCancellationRequested(); return ValueTask.FromResult(Read(offset, destination.Span)); }
        public IRandomAccessSource Slice(long offset, long length, string? name = null) => new SourceSlice(this, offset, length, name);
        public void Dispose() { if (_data is null) return; NativeMemory.AlignedFree(_data); _data = null; }
    }
}

