using System.Diagnostics;
using System.Reflection.PortableExecutable;
using System.Text;
using System.Runtime.InteropServices;
using UnityAssetExplorer.Core.Assets.Animation.AnimationClip;
using UnityAssetExplorer.Core.IO;
using UnityAssetExplorer.Core.IO.Cache;

namespace UnityAssetExplorer.Native.Assets.Animation.Acl;

/// <summary>Reuses the audited official DLL in an isolated, single-request worker. It owns no shared mutable codec state.</summary>
public sealed class AnimeStudioAclDecoder : IAclDecoder, IDisposable
{
    private enum WorkerMode { Normal, Sr, Mhy, ZzzSplit }
    private readonly AclDecoderOptions _options; private int _disposed;
    private readonly Lock _identityGate = new();
    private FileStream? _libraryIdentityLease;
    private FileStream? _srLibraryIdentityLease;
    private FileStream? _mhyLibraryIdentityLease;
    private FileStream? _zzzLibraryIdentityLease;
    private FileStream? _workerIdentityLease;

    /// <summary>Uses the packaged console host and audited DLL; the caller only selects cache routing.</summary>
    public AnimeStudioAclDecoder(CacheOptions cache)
        : this(new AclDecoderOptions { Cache = cache ?? throw new ArgumentNullException(nameof(cache)) }) { }

    public AnimeStudioAclDecoder(AclDecoderOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (!Path.IsPathFullyQualified(options.WorkerExecutablePath) || options.WorkerExecutablePath.StartsWith("\\\\", StringComparison.Ordinal))
            throw new ArgumentException("ACL worker executable must be an explicit full local path.", nameof(options));
        _options = options with { WorkerArguments = Array.AsReadOnly(options.WorkerArguments.ToArray()) };
    }
    public IAclDecodedSamples Decode(AclAnimationData data, AnimationClipStreamingData? streamingData, CancellationToken cancellationToken = default)
    {        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this); cancellationToken.ThrowIfCancellationRequested();
        var shape = AclInputValidator.Validate(data, streamingData, cancellationToken);
        var split = data.Storage == AclAnimationStorage.SplitTransformScalarTracks;
        using var worker = StartWorker(split ? WorkerMode.ZzzSplit : WorkerMode.Normal);
        using var cancel = cancellationToken.Register(static state => Kill((Process)state!), worker);
        TempCache? cache = null;
        try
        {
            using (var writer = new BinaryWriter(worker.StandardInput.BaseStream, Encoding.UTF8, false))
            {
                if (split)
                {
                    var scalarTracks = data.ScalarTracks;
                    writer.Write(AclWorker.SplitRequestMagic); writer.Write(data.CurveCount);
                    writer.Write(data.Tracks.Length); writer.Write(scalarTracks?.Length ?? 0);
                    writer.Write(data.Database.Length); writer.Write(shape.BulkLength);
                    SourceExtensions.CopyTo(data.Tracks, writer.BaseStream, cancellationToken);
                    if (scalarTracks is not null)
                        SourceExtensions.CopyTo(scalarTracks, writer.BaseStream, cancellationToken);
                    SourceExtensions.CopyTo(data.Database, writer.BaseStream, cancellationToken);
                    if (shape.BulkLength > 0)
                        SourceExtensions.CopyTo(streamingData!.Source!, writer.BaseStream, cancellationToken);
                }
                else
                {
                    writer.Write(AclWorker.RequestMagic); writer.Write(data.CurveCount); writer.Write(data.ScalarCurveCount);
                    writer.Write(data.Tracks.Length); writer.Write(data.Database.Length); writer.Write(shape.BulkLength);
                    SourceExtensions.CopyTo(data.Tracks, writer.BaseStream, cancellationToken);
                    SourceExtensions.CopyTo(data.Database, writer.BaseStream, cancellationToken);
                    if (shape.BulkLength > 0)
                        SourceExtensions.CopyTo(streamingData!.Source!, writer.BaseStream, cancellationToken);
                }
            }
            using var reader = new BinaryReader(worker.StandardOutput.BaseStream, Encoding.UTF8, true);
            if (!reader.ReadBytes(8).AsSpan().SequenceEqual(AclWorker.ResponseMagic)) throw new InvalidDataException("ACL worker failed before a valid response (native failure or protocol error).");
            var status = reader.ReadInt32(); if (status != 0) throw new InvalidDataException("ACL worker: " + reader.ReadString());
            if (reader.ReadUInt32() != shape.Frames || reader.ReadUInt32() != shape.Channels || reader.ReadSingle() != shape.Rate)
                throw new InvalidDataException("ACL worker response shape is not the validated input shape.");
            cache = new TempCache(_options.Cache);
            var length = checked(((long)shape.Frames + shape.Values) * 4);
            IRandomAccessSource source;
            var key = cache.CreateKey("acl-decoded");
            using (var target = cache.CreateWriteStream(key, expectedLength: length, cancellationToken: cancellationToken))
                CopyExactly(reader.BaseStream, target, length, cancellationToken);
            source = cache.OpenSource(key);
            if (reader.BaseStream.ReadByte() != -1) throw new InvalidDataException("ACL worker produced undeclared output bytes.");
            if (!WaitForExit(worker))
                throw new InvalidDataException("ACL worker did not exit after producing its response.");
            cancellationToken.ThrowIfCancellationRequested();
            if (worker.ExitCode != 0) throw new InvalidDataException($"ACL worker exited with code {worker.ExitCode}.");
            var result = new Samples(cache, source, shape); cache = null; return result;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (cancellationToken.IsCancellationRequested &&
            ex is IOException or InvalidDataException or ObjectDisposedException or System.ComponentModel.Win32Exception)
        { throw new OperationCanceledException(cancellationToken); }
        finally { StopAndReap(worker); cache?.Dispose(); }
    }
    public IAclDecodedSamples DecodeTracks(IRandomAccessSource tracks, CancellationToken cancellationToken = default)    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        cancellationToken.ThrowIfCancellationRequested();
        var shape = AclRawTracksValidator.Validate(tracks, cancellationToken);
        using var worker = StartWorker();
        using var cancel = cancellationToken.Register(static state => Kill((Process)state!), worker);
        TempCache? cache = null;
        try
        {
            using (var writer = new BinaryWriter(worker.StandardInput.BaseStream, Encoding.UTF8, false))
            {
                writer.Write(AclWorker.RawRequestMagic); writer.Write(tracks.Length);
                SourceExtensions.CopyTo(tracks, writer.BaseStream, cancellationToken);
            }
            using var reader = new BinaryReader(worker.StandardOutput.BaseStream, Encoding.UTF8, true);
            if (!reader.ReadBytes(8).AsSpan().SequenceEqual(AclWorker.ResponseMagic)) throw new InvalidDataException("ACL worker failed before a valid response (native failure or protocol error).");
            var status = reader.ReadInt32(); if (status != 0) throw new InvalidDataException("ACL worker: " + reader.ReadString());
            if (reader.ReadUInt32() != shape.Frames || reader.ReadUInt32() != shape.Channels || reader.ReadSingle() != shape.SampleRate)
                throw new InvalidDataException("ACL worker response shape is not the validated input shape.");
            cache = new TempCache(_options.Cache);
            var length = checked(((long)shape.Frames + shape.Values) * 4);
            IRandomAccessSource source;
            var key = cache.CreateKey("acl-decoded");
            using (var target = cache.CreateWriteStream(key, expectedLength: length, cancellationToken: cancellationToken))
                CopyExactly(reader.BaseStream, target, length, cancellationToken);
            source = cache.OpenSource(key);
            if (reader.BaseStream.ReadByte() != -1) throw new InvalidDataException("ACL worker produced undeclared output bytes.");
            if (!WaitForExit(worker))
                throw new InvalidDataException("ACL worker did not exit after producing its response.");
            cancellationToken.ThrowIfCancellationRequested();
            if (worker.ExitCode != 0) throw new InvalidDataException($"ACL worker exited with code {worker.ExitCode}.");
            var result = new RawSamples(cache, source, shape.Channels, shape.Frames, shape.SampleRate); cache = null; return result;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (cancellationToken.IsCancellationRequested &&
            ex is IOException or InvalidDataException or ObjectDisposedException or System.ComponentModel.Win32Exception)
        { throw new OperationCanceledException(cancellationToken); }
        finally { StopAndReap(worker); cache?.Dispose(); }
    }

    public IAclDecodedSamples DecodeUniformlySampled(IRandomAccessSource clip, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ArgumentNullException.ThrowIfNull(clip);
        cancellationToken.ThrowIfCancellationRequested();
        if (clip.Length < 12) throw new InvalidDataException("ACL SR clip is smaller than its header.");
        using var worker = StartWorker(WorkerMode.Sr);
        using var cancel = cancellationToken.Register(static state => Kill((Process)state!), worker);
        TempCache? cache = null;
        try
        {
            using (var writer = new BinaryWriter(worker.StandardInput.BaseStream, Encoding.UTF8, false))
            {
                writer.Write(AclWorker.SrRequestMagic); writer.Write(clip.Length);
                SourceExtensions.CopyTo(clip, writer.BaseStream, cancellationToken);
            }
            using var reader = new BinaryReader(worker.StandardOutput.BaseStream, Encoding.UTF8, true);
            if (!reader.ReadBytes(8).AsSpan().SequenceEqual(AclWorker.ResponseMagic))
                throw new InvalidDataException("ACL SR worker failed before a valid response (native failure or protocol error).");
            var status = reader.ReadInt32();
            if (status != 0) throw new InvalidDataException("ACL SR worker: " + reader.ReadString());
            var frames = reader.ReadUInt32();
            var channels = reader.ReadUInt32();
            var rate = reader.ReadSingle();
            if (frames == 0 || channels == 0 || frames > int.MaxValue || channels > int.MaxValue ||
                !float.IsFinite(rate) || rate <= 0)
                throw new InvalidDataException("ACL SR worker returned invalid frame/channel metadata.");
            cache = new TempCache(_options.Cache);
            var length = checked(((long)frames + (long)frames * channels) * 4);
            IRandomAccessSource source;
            var key = cache.CreateKey("acl-sr-decoded");
            using (var target = cache.CreateWriteStream(key, expectedLength: length, cancellationToken: cancellationToken))
                CopyExactly(reader.BaseStream, target, length, cancellationToken);
            source = cache.OpenSource(key);
            if (reader.BaseStream.ReadByte() != -1) throw new InvalidDataException("ACL SR worker produced undeclared output bytes.");
            if (!WaitForExit(worker))
                throw new InvalidDataException("ACL worker did not exit after producing its response.");
            cancellationToken.ThrowIfCancellationRequested();
            if (worker.ExitCode != 0) throw new InvalidDataException($"ACL SR worker exited with code {worker.ExitCode}.");
            var result = new RawSamples(cache, source, channels, frames, rate);
            cache = null;
            return result;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (cancellationToken.IsCancellationRequested &&
            ex is IOException or InvalidDataException or ObjectDisposedException or System.ComponentModel.Win32Exception)
        { throw new OperationCanceledException(cancellationToken); }
        finally { StopAndReap(worker); cache?.Dispose(); }
    }

    public IAclDecodedSamples DecodeUniformlySampledMhy(IRandomAccessSource clip,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ArgumentNullException.ThrowIfNull(clip);
        cancellationToken.ThrowIfCancellationRequested();
        if (clip.Length < 12) throw new InvalidDataException("ACL MHY clip is smaller than its header.");
        using var worker = StartWorker(WorkerMode.Mhy);
        using var cancel = cancellationToken.Register(static state => Kill((Process)state!), worker);
        TempCache? cache = null;
        try
        {
            using (var writer = new BinaryWriter(worker.StandardInput.BaseStream, Encoding.UTF8, false))
            {
                writer.Write(AclWorker.MhyRequestMagic); writer.Write(clip.Length);
                SourceExtensions.CopyTo(clip, writer.BaseStream, cancellationToken);
            }
            using var reader = new BinaryReader(worker.StandardOutput.BaseStream, Encoding.UTF8, true);
            if (!reader.ReadBytes(8).AsSpan().SequenceEqual(AclWorker.ResponseMagic))
                throw new InvalidDataException("ACL MHY worker failed before a valid response (native failure or protocol error).");
            var status = reader.ReadInt32();
            if (status != 0) throw new InvalidDataException("ACL MHY worker: " + reader.ReadString());
            var frames = reader.ReadUInt32();
            var channels = reader.ReadUInt32();
            var rate = reader.ReadSingle();
            if (frames == 0 || channels == 0 || frames > int.MaxValue || channels > int.MaxValue ||
                !float.IsFinite(rate) || rate <= 0)
                throw new InvalidDataException("ACL MHY worker returned invalid frame/channel metadata.");
            cache = new TempCache(_options.Cache);
            var length = checked(((long)frames + (long)frames * channels) * 4);
            IRandomAccessSource source;
            var key = cache.CreateKey("acl-mhy-decoded");
            using (var target = cache.CreateWriteStream(key, expectedLength: length, cancellationToken: cancellationToken))
                CopyExactly(reader.BaseStream, target, length, cancellationToken);
            source = cache.OpenSource(key);
            if (reader.BaseStream.ReadByte() != -1) throw new InvalidDataException("ACL MHY worker produced undeclared output bytes.");
            if (!WaitForExit(worker))
                throw new InvalidDataException("ACL MHY worker did not exit after producing its response.");
            cancellationToken.ThrowIfCancellationRequested();
            if (worker.ExitCode != 0) throw new InvalidDataException($"ACL MHY worker exited with code {worker.ExitCode}.");
            var result = new RawSamples(cache, source, channels, frames, rate);
            cache = null;
            return result;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (cancellationToken.IsCancellationRequested &&
            ex is IOException or InvalidDataException or ObjectDisposedException or System.ComponentModel.Win32Exception)
        { throw new OperationCanceledException(cancellationToken); }
        finally { StopAndReap(worker); cache?.Dispose(); }
    }

    private Process StartWorker(WorkerMode mode = WorkerMode.Normal)
    {
        var libraryPath = mode switch
        {
            WorkerMode.Sr => _options.SrLibraryPath,
            WorkerMode.Mhy => _options.MhyLibraryPath,
            WorkerMode.ZzzSplit => _options.ZzzLibraryPath,
            _ => _options.LibraryPath,
        };
        lock (_identityGate)
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            var libraryLease = mode switch
            {
                WorkerMode.Sr => _srLibraryIdentityLease,
                WorkerMode.Mhy => _mhyLibraryIdentityLease,
                WorkerMode.ZzzSplit => _zzzLibraryIdentityLease,
                _ => _libraryIdentityLease,
            };
            if (libraryLease is null)
            {
                // Validate once per decoder and keep a read-only, non-delete-sharing lease so
                // the audited binary cannot change between requests. Each isolated worker still
                // validates its own input and DLL before entering the native ABI.
                var lease = new FileStream(libraryPath, FileMode.Open, FileAccess.Read, FileShare.Read);
                FileStream? newWorkerLease = null;
                FileStream? databaseLease = null;
                try
                {
                    switch (mode)
                    {
                        case WorkerMode.Sr: AclSrLegacyLibrary.ValidateIdentity(libraryPath); break;
                        case WorkerMode.Mhy: AclMhyLegacyLibrary.ValidateIdentity(libraryPath); break;
                        case WorkerMode.ZzzSplit:
                            AclZzzLibrary.ValidateIdentity(libraryPath);
                            if (_libraryIdentityLease is null)
                            {
                                databaseLease = new FileStream(_options.LibraryPath, FileMode.Open, FileAccess.Read, FileShare.Read);
                                AclLegacyLibrary.ValidateIdentity(_options.LibraryPath);
                            }
                            break;
                        default: AclLegacyLibrary.ValidateIdentity(libraryPath); break;
                    }

                    if (_workerIdentityLease is null)
                    {
                        newWorkerLease = new FileStream(_options.WorkerExecutablePath, FileMode.Open, FileAccess.Read, FileShare.Read);
                        using var pe = new PEReader(newWorkerLease, PEStreamOptions.LeaveOpen);
                        if (pe.PEHeaders.CoffHeader.Machine != Machine.Amd64 ||
                            pe.PEHeaders.PEHeader?.Magic != PEMagic.PE32Plus ||
                            pe.PEHeaders.PEHeader.Subsystem != Subsystem.WindowsCui)
                            throw new BadImageFormatException($"ACL worker '{_options.WorkerExecutablePath}' must be an AMD64 console executable, not a GUI host.");
                        _workerIdentityLease = newWorkerLease;
                        newWorkerLease = null;
                    }
                }
                catch { databaseLease?.Dispose(); newWorkerLease?.Dispose(); lease.Dispose(); throw; }
                switch (mode)
                {
                    case WorkerMode.Sr: _srLibraryIdentityLease = lease; break;
                    case WorkerMode.Mhy: _mhyLibraryIdentityLease = lease; break;
                    case WorkerMode.ZzzSplit: _zzzLibraryIdentityLease = lease; break;
                    default: _libraryIdentityLease = lease; break;
                }
                if (databaseLease is not null) _libraryIdentityLease = databaseLease;
            }
            if (mode == WorkerMode.ZzzSplit && _libraryIdentityLease is null)
            {
                var databaseLease = new FileStream(_options.LibraryPath, FileMode.Open, FileAccess.Read, FileShare.Read);
                try { AclLegacyLibrary.ValidateIdentity(_options.LibraryPath); }
                catch { databaseLease.Dispose(); throw; }
                _libraryIdentityLease = databaseLease;
            }
        }

        // The host is a separate console executable. CREATE_NO_WINDOW now suppresses both a
        // console window and GUI startup cursor feedback; no WinForms initialization is involved.
        var start = new ProcessStartInfo(_options.WorkerExecutablePath)
        { UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, CreateNoWindow = true };
        foreach (var argument in _options.WorkerArguments) start.ArgumentList.Add(argument);
        start.ArgumentList.Add(libraryPath);
        try { return Process.Start(start) ?? throw new IOException("ACL console worker could not be started."); }
        catch (System.ComponentModel.Win32Exception ex)
        {
            throw new IOException($"Could not start ACL console worker '{_options.WorkerExecutablePath}': {ex.Message}", ex);
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        lock (_identityGate)
        {
            _libraryIdentityLease?.Dispose();
            _libraryIdentityLease = null;
            _srLibraryIdentityLease?.Dispose();
            _srLibraryIdentityLease = null;
            _mhyLibraryIdentityLease?.Dispose();
            _mhyLibraryIdentityLease = null;
            _zzzLibraryIdentityLease?.Dispose();
            _zzzLibraryIdentityLease = null;
            _workerIdentityLease?.Dispose();
            _workerIdentityLease = null;
        }
    }
    private const int WorkerExitTimeoutMilliseconds = 30_000;

    private static void Kill(Process process)
    {
        try
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or
            NotSupportedException)
        {
            // Cleanup is best-effort; a kill failure must not escape a cancellation callback or a finally.
        }
    }

    private static bool WaitForExit(Process process)
        => process.WaitForExit(WorkerExitTimeoutMilliseconds);

    private static void StopAndReap(Process process)
    {
        Kill(process);
        try
        {
            WaitForExit(process);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or
            NotSupportedException)
        {
            // A reap failure in a finally must not replace the original exception.
        }
    }
    private static void CopyExactly(Stream input, Stream output, long length, CancellationToken ct)
    {
        var buffer = new byte[65536];
        while (length > 0)
        { ct.ThrowIfCancellationRequested(); var count = (int)Math.Min(length, buffer.Length); var read = input.Read(buffer, 0, count);
          if (read <= 0) throw new EndOfStreamException("ACL worker response was truncated."); output.Write(buffer, 0, read); length -= read; }
    }
    private static void ReadExactly(Stream input, byte[] bytes, CancellationToken ct)
    {
        var offset = 0;
        while (offset < bytes.Length)
        { ct.ThrowIfCancellationRequested(); var read = input.Read(bytes, offset, Math.Min(65536, bytes.Length - offset));
          if (read <= 0) throw new EndOfStreamException("ACL worker response was truncated."); offset += read; }
    }
    private sealed class RawSamples(TempCache cache, IRandomAccessSource source, uint channels, uint frames, float rate) : IAclDecodedSamples
    {
        private readonly Lock _gate = new(); private bool _disposed;
        public uint ChannelCount => channels; public uint SampleCount => frames; public float SampleRate => rate;
        public float ReadFrame(uint sampleIndex, Span<float> destination, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (sampleIndex >= SampleCount || destination.Length < ChannelCount) throw new ArgumentOutOfRangeException(nameof(sampleIndex));
            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                Span<byte> time = stackalloc byte[4]; source.ReadExactly(sampleIndex * 4L, time);
                var values = destination[..checked((int)ChannelCount)];
                source.ReadExactly(checked((long)SampleCount * 4 + sampleIndex * (long)ChannelCount * 4), MemoryMarshal.AsBytes(values));
                cancellationToken.ThrowIfCancellationRequested(); return System.Buffers.Binary.BinaryPrimitives.ReadSingleLittleEndian(time);
            }
        }
        public void Dispose() { lock (_gate) { if (_disposed) return; _disposed = true; source.Dispose(); cache.Dispose(); } }
    }

    private sealed class Samples(TempCache cache, IRandomAccessSource source, AclInputValidator.Input shape) : IAclDecodedSamples
    {
        private readonly Lock _gate = new(); private bool _disposed;
        public uint ChannelCount => shape.Channels; public uint SampleCount => shape.Frames; public float SampleRate => shape.Rate;
        public float ReadFrame(uint sampleIndex, Span<float> destination, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (sampleIndex >= SampleCount || destination.Length < ChannelCount) throw new ArgumentOutOfRangeException(nameof(sampleIndex));
            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                Span<byte> time = stackalloc byte[4]; source.ReadExactly(sampleIndex * 4L, time);
                var values = destination[..checked((int)ChannelCount)];
                source.ReadExactly(checked((long)SampleCount * 4 + sampleIndex * (long)ChannelCount * 4), MemoryMarshal.AsBytes(values));
                cancellationToken.ThrowIfCancellationRequested(); return System.Buffers.Binary.BinaryPrimitives.ReadSingleLittleEndian(time);
            }
        }
        public void Dispose() { lock (_gate) { if (_disposed) return; _disposed = true; source.Dispose(); cache.Dispose(); } }
    }
}
