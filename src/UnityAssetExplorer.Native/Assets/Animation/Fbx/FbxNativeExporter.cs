using System.Buffers;
using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using UnityAssetExplorer.Core.Assets.GameObject;
using UnityAssetExplorer.Core.Export;
using UnityAssetExplorer.Core.IO;

namespace UnityAssetExplorer.Native.Assets.Animation.Fbx;

/// <summary>
/// Binary-only FBX backend using the AnimeStudio FBXNative C ABI (FBX SDK 2020.3.7, statically
/// linked). Core supplies already converted glTF-space accessors; this class only sequences the
/// native calls. ASCII FBX is intentionally not exposed.
/// </summary>
public sealed class FbxNativeExporter : IFbxExporter, IDisposable
{
    public void Dispose()
    {
        // The native module is process-wide and intentionally stays loaded; there is no per-run
        // native object owned by this facade.
    }

    internal const string DllName = "AnimeStudio.FBXNative";
    internal const string ExpectedSha256 = "E2D34781E397370E86B46C1000678E61319AA8B4C0C9CA3DC83C6F38174E26D0";
    internal const long ExpectedLength = 4_653_056;
    private readonly string _libraryPath;
    private readonly Lock _availabilityGate = new();
    private volatile bool _available;
    private string? _reason;

    public FbxNativeExporter(string? libraryPath = null)
    {
        var path = Path.GetFullPath(libraryPath ?? Path.Combine(AppContext.BaseDirectory,
            "native", "win-x64", DllName + ".dll"));
        var root = Path.GetPathRoot(path);
        if (root is not null && root.StartsWith(@"\\", StringComparison.Ordinal) &&
            !(root.Length == 7 && root.StartsWith(@"\\?\", StringComparison.Ordinal) && root[5] == ':'))
        {
            throw new ArgumentException("FBX native library must be a local drive path, not a network or device path.",
                nameof(libraryPath));
        }
        _libraryPath = path;
    }

    public bool IsAvailable
    {
        get
        {
            if (_available) return true;
            lock (_availabilityGate)
            {
                if (_available) return true;
                if (FbxNative.TryLoad(_libraryPath, out _reason)) _available = true;
                return _available;
            }
        }
    }

    public string? UnavailableReason
    {
        get
        {
            _ = IsAvailable;
            return _available ? null : _reason;
        }
    }

    public void Export(string path, FbxExportModel model, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(model);
        if (!IsAvailable) throw new NotSupportedException(_reason);
        FbxNative.Export(path, model, cancellationToken);
    }
}

internal static class FbxNative
{
    private static readonly Lock Gate = new();
    private static readonly Lock ExportGate = new();
    private static string? _resolvedPath;
    private static string? _reason;
    private static bool _finalFailure;
    private static volatile string? _loadedPath;
    private static bool _resolverInstalled;

    public static bool TryLoad(string path, out string? reason)
    {
        lock (Gate)
        {
            if (string.Equals(_resolvedPath, path, StringComparison.OrdinalIgnoreCase) &&
                (_reason is null || _finalFailure))
            {
                reason = _reason;
                return reason is null;
            }

            try
            {
                if (!File.Exists(path))
                    throw new FileNotFoundException($"FBX Native library was not found at '{path}'.", path);
                var info = new FileInfo(path);
                if (info.Length != FbxNativeExporter.ExpectedLength)
                    throw new InvalidDataException($"FBX Native length {info.Length} does not match the audited binary.");
                using (var stream = File.OpenRead(path))
                {
                    var hash = Convert.ToHexString(SHA256.HashData(stream));
                    if (!string.Equals(hash, FbxNativeExporter.ExpectedSha256, StringComparison.Ordinal))
                        throw new InvalidDataException("FBX Native SHA-256 does not match the audited binary.");
                }
                InstallResolver();
                NativeLibrary.Load(path);
                // Commit the cache only after the module actually loaded, so an escaping exception
                // cannot leave a "path matched, reason empty" state that reports availability.
                _resolvedPath = path;
                _reason = null;
                _finalFailure = true;
                _loadedPath = path;
                reason = null;
                return true;
            }
            catch (Exception ex) when (ex is BadImageFormatException or InvalidDataException or ArgumentException)
            {
                _resolvedPath = path;
                _reason = "FBX Native backend unavailable: " + ex.Message;
                _finalFailure = true;
                reason = _reason;
                return false;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
                DllNotFoundException or System.ComponentModel.Win32Exception)
            {
                // Transient I/O failures (deployment, AV lock, sharing, a missing file that may
                // still be deployed) are not cached forever.
                _resolvedPath = path;
                _reason = "FBX Native backend unavailable: " + ex.Message;
                _finalFailure = false;
                reason = _reason;
                return false;
            }
        }
    }

    private static void InstallResolver()
    {
        if (_resolverInstalled) return;
        try
        {
            NativeLibrary.SetDllImportResolver(typeof(FbxNative).Assembly, Resolve);
        }
        catch (InvalidOperationException)
        {
            // Another component installed a resolver for this assembly; the absolute load above
            // still makes the module available by name on Windows.
        }
        _resolverInstalled = true;
    }

    private static IntPtr Resolve(string name, System.Reflection.Assembly assembly, DllImportSearchPath? searchPath)
    {
        var loadedPath = _loadedPath;
        if (!string.Equals(name, FbxNativeExporter.DllName, StringComparison.Ordinal) || loadedPath is null)
            return IntPtr.Zero;
        return NativeLibrary.Load(loadedPath);
    }

    public static void Export(string path, FbxExportModel model, CancellationToken cancellationToken)
    {
        // The FBX SDK backend is process-wide and not re-entrant; serialize every native export.
        lock (ExportGate) ExportCore(path, model, cancellationToken);
    }

    private static void ExportCore(string path, FbxExportModel model, CancellationToken cancellationToken)
    {
        var context = AsFbxCreateContext();
        if (context == IntPtr.Zero) throw new InvalidOperationException("FBX Native returned a null context.");
        try
        {
            if (!AsFbxInitializeContext(context, path, 1f, 0, false, false, out var error))
                throw new InvalidDataException("FBX initialization failed: " +
                    (Marshal.PtrToStringUTF8(error) ?? "unknown native error"));
            var root = AsFbxGetSceneRootNode(context);
            var handles = new IntPtr[model.Nodes.Count];
            for (var i = 0; i < model.Nodes.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var node = model.Nodes[i];
                if (node.Parent >= i)
                    throw new InvalidDataException(
                        $"FBX node '{node.Name}' references parent {node.Parent}, which is not an earlier node.");
                var parent = node.Parent < 0 ? root : handles[node.Parent];
                AsUtilQuaternionToEuler(node.RotationX, node.RotationY, node.RotationZ, node.RotationW,
                    out var rotationX, out var rotationY, out var rotationZ);
                handles[i] = AsFbxExportSingleFrame(context, parent, node.Name, node.Name,
                    node.PositionX, node.PositionY, node.PositionZ,
                    rotationX, rotationY, rotationZ,
                    node.ScaleX, node.ScaleY, node.ScaleZ);
                if (handles[i] == IntPtr.Zero)
                    throw new InvalidDataException("FBX Native failed to create frame '" + node.Name + "'.");
            }

            var jointNodes = new HashSet<int>();
            foreach (var skin in model.Skins)
                foreach (var joint in skin.JointNodeIndices) jointNodes.Add(joint);
            for (var i = 0; i < handles.Length; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (jointNodes.Contains(i)) AsFbxSetJointsNode_CastToBone(context, handles[i], 1f);
                else AsFbxSetJointsNode_Generic(context, handles[i]);
            }

            var materialPointers = CreateMaterials(context, model);
            ExportMeshes(context, model, handles, materialPointers, cancellationToken);
            if (model.Animations.Count > 0) ExportAnimations(context, model, handles, cancellationToken);
            AsFbxExportScene(context);
        }
        finally
        {
            AsFbxDisposeContext(ref context);
        }
    }

    private static IntPtr[] CreateMaterials(IntPtr context, FbxExportModel model)
    {
        var pointers = new IntPtr[model.Materials.Count];
        var textureCount = model.Materials.Count(static material => material.TexturePath is not null);
        AsFbxPrepareMaterials(context, model.Materials.Count, textureCount);
        for (var i = 0; i < model.Materials.Count; i++)
        {
            var material = model.Materials[i];
            var color = material.BaseColor;
            if (color.Length < 3)
                throw new InvalidDataException($"FBX material '{material.Name}' has no RGB base color.");
            var pointer = AsFbxCreateMaterial(context, material.Name, color[0], color[1], color[2],
                0.2f, 0.2f, 0.2f, 0f, 0f, 0f, 0.2f, 0.2f, 0.2f, 0f, 0f, 0f, 20f, 0f);
            if (pointer == IntPtr.Zero)
                throw new InvalidDataException($"FBX material '{material.Name}' could not be created.");
            pointers[i] = pointer;
            if (material.TexturePath is { } texturePath)
            {
                var texture = AsFbxCreateTexture(context, texturePath);
                if (texture == IntPtr.Zero)
                    throw new InvalidDataException($"FBX texture '{texturePath}' could not be created.");
                AsFbxLinkTexture(0, texture, pointer, 0, 0, 1, 1);
            }
        }
        return pointers;
    }

    private static void ExportMeshes(IntPtr context, FbxExportModel model, IntPtr[] handles,
        IntPtr[] materials, CancellationToken cancellationToken)
    {
        for (var nodeIndex = 0; nodeIndex < model.Nodes.Count; nodeIndex++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var node = model.Nodes[nodeIndex];
            if (node.Mesh >= model.Meshes.Count)
                throw new InvalidDataException($"FBX node '{node.Name}' references mesh {node.Mesh} outside the model.");
            if (node.Skin >= model.Skins.Count)
                throw new InvalidDataException($"FBX node '{node.Name}' references skin {node.Skin} outside the model.");
            if (node.Mesh < 0) continue;
            var mesh = model.Meshes[node.Mesh];
            var frame = handles[nodeIndex];
            var positions = ReadFloats(mesh.Positions, 3, cancellationToken);
            var normals = mesh.Normals is null ? null : ReadFloats(mesh.Normals, 3, cancellationToken);
            var uvs = mesh.Uvs is null ? null : ReadFloats(mesh.Uvs, 2, cancellationToken);
            var vertexCount = positions.Length / 3;
            var meshPointer = AsFbxMeshCreateMesh(context, frame);
            AsFbxMeshInitControlPoints(meshPointer, vertexCount);
            if (normals is not null) AsFbxMeshCreateElementNormal(meshPointer);
            if (uvs is not null) AsFbxMeshCreateUV(meshPointer, 0, 0);
            AsFbxMeshCreateElementMaterial(meshPointer);

            var slots = new Dictionary<int, int>();
            for (var v = 0; v < vertexCount; v++)
            {
                if ((v & 1023) == 0) cancellationToken.ThrowIfCancellationRequested();
                AsFbxMeshSetControlPoint(meshPointer, v, positions[v * 3], positions[v * 3 + 1], positions[v * 3 + 2]);
                if (normals is not null)
                    AsFbxMeshElementNormalAdd(meshPointer, 0, normals[v * 3], normals[v * 3 + 1], normals[v * 3 + 2]);
                if (uvs is not null)
                    AsFbxMeshElementUVAdd(meshPointer, 0, uvs[v * 2], uvs[v * 2 + 1]);
            }

            foreach (var primitive in mesh.Primitives)
            {
                var materialIndex = primitive.Material >= 0 && primitive.Material < materials.Length
                    ? primitive.Material : -1;
                var slot = 0;
                if (materialIndex >= 0)
                {
                    if (!slots.TryGetValue(materialIndex, out slot))
                    {
                        slot = AsFbxAddMaterialToFrame(frame, materials[materialIndex]);
                        slots.Add(materialIndex, slot);
                    }
                }
                var indices = ReadUInts(primitive.Indices, 1, cancellationToken);
                if (indices.Length % 3 != 0)
                    throw new InvalidDataException("FBX primitive is not a complete triangle list.");
                for (var i = 0; i < indices.Length; i += 3)
                {
                    if ((i & 1023) == 0) cancellationToken.ThrowIfCancellationRequested();
                    var a = indices[i]; var b = indices[i + 1]; var c = indices[i + 2];
                    if (a >= vertexCount || b >= vertexCount || c >= vertexCount)
                        throw new InvalidDataException("FBX primitive index exceeds its vertex count.");
                    AsFbxMeshAddPolygon(meshPointer, slot, (int)a, (int)b, (int)c);
                }
            }

            if (node.Skin >= 0 && mesh.Joints is not null && mesh.Weights is not null)
                ExportSkin(context, model, node.Skin, mesh.Joints!, mesh.Weights!, frame, meshPointer,
                    vertexCount, handles, cancellationToken);
        }
    }

    private static void ExportSkin(IntPtr context, FbxExportModel model, int skinIndex, GltfAccessorData jointAccessor,
        GltfAccessorData weightAccessor, IntPtr frame, IntPtr meshPointer, int vertexCount, IntPtr[] handles,
        CancellationToken cancellationToken)
    {
        var skin = model.Skins[skinIndex];
        var clusterArray = AsFbxMeshCreateClusterArray(skin.JointNodeIndices.Count);
        var skinContext = IntPtr.Zero;
        try
        {
            for (var i = 0; i < skin.JointNodeIndices.Count; i++)
            {
                var nodeIndex = skin.JointNodeIndices[i];
                if ((uint)nodeIndex >= (uint)handles.Length)
                    throw new InvalidDataException($"FBX skin joint index {nodeIndex} is outside the exported node list.");
                var handle = handles[nodeIndex];
                AsFbxMeshAddCluster(clusterArray, handle == IntPtr.Zero ? IntPtr.Zero :
                    AsFbxMeshCreateCluster(context, handle));
            }

            var joints = ReadUInts(jointAccessor, 4, cancellationToken);
            var weights = ReadFloats(weightAccessor, 4, cancellationToken);
            if (joints.Length != vertexCount * 4 || weights.Length != joints.Length)
                throw new InvalidDataException("FBX skin attributes do not match the vertex count.");
            for (var v = 0; v < vertexCount; v++)
            {
                if ((v & 255) == 0) cancellationToken.ThrowIfCancellationRequested();
                for (var axis = 0; axis < 4; axis++)
                {
                    var weight = weights[v * 4 + axis];
                    if (!(weight > 0)) continue;
                    var joint = joints[v * 4 + axis];
                    if (joint < skin.JointNodeIndices.Count)
                        AsFbxMeshSetBoneWeight(clusterArray, (int)joint, v, weight);
                }
            }

            skinContext = AsFbxMeshCreateSkinContext(context, frame);
            var matrices = ReadFloats(skin.InverseBindMatrices, 16, cancellationToken);
            if ((long)matrices.Length < (long)skin.JointNodeIndices.Count * 16)
                throw new InvalidDataException("FBX inverse-bind matrix count is smaller than the joint count.");
            // glTF MAT4 accessors are column-major. The native C ABI (AnimeStudio/FBX) consumes
            // the same 16 floats as row-major FbxAMatrix fields, so transpose once at this boundary.
            TransposeMatrices(matrices);
            for (var i = 0; i < skin.JointNodeIndices.Count; i++)
            {
                if (!FbxClusterArray_HasItemAt(clusterArray, i)) continue;
                unsafe
                {
                    fixed (float* matrix = &matrices[i * 16])
                        AsFbxMeshSkinAddCluster(skinContext, clusterArray, i, matrix);
                }
            }
            AsFbxMeshAddDeformer(skinContext, meshPointer);
        }
        finally
        {
            if (skinContext != IntPtr.Zero) AsFbxMeshDisposeSkinContext(ref skinContext);
            AsFbxMeshDisposeClusterArray(ref clusterArray);
        }
    }

    private static void ExportAnimations(IntPtr context, FbxExportModel model, IntPtr[] handles,
        CancellationToken cancellationToken)
    {
        var animContext = AsFbxAnimCreateContext(false);
        try
        {
            foreach (var animation in model.Animations)
            {
                AsFbxAnimPrepareStackAndLayer(context, animContext, string.IsNullOrWhiteSpace(animation.Name)
                    ? "Take" : animation.Name);
                foreach (var channel in animation.Channels)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (channel.Node < 0 || channel.Node >= handles.Length) continue;
                    if (channel.Path is not ("translation" or "rotation" or "scale")) continue;
                    var times = ReadFloats(channel.Times, 1, cancellationToken);
                    var components = channel.Path == "rotation" ? 4 : 3;
                    var values = ReadFloats(channel.Values, components, cancellationToken);
                    var cubic = string.Equals(channel.Interpolation, "CUBICSPLINE", StringComparison.Ordinal);
                    var stride = cubic ? 3 : 1;
                    if ((long)values.Length < (long)times.Length * stride * components)
                        throw new InvalidDataException("FBX animation values are shorter than its key times.");
                    AsFbxAnimLoadCurves(handles[channel.Node], animContext);
                    AsFbxAnimBeginKeyModify(animContext);
                    for (var i = 0; i < times.Length; i++)
                    {
                        var at = (i * stride + (cubic ? 1 : 0)) * components;
                        switch (channel.Path)
                        {
                            case "translation":
                                AsFbxAnimAddTranslationKey(animContext, times[i], values[at], values[at + 1], values[at + 2]);
                                break;
                            case "scale":
                                AsFbxAnimAddScalingKey(animContext, times[i], values[at], values[at + 1], values[at + 2]);
                                break;
                            case "rotation":
                                AsUtilQuaternionToEuler(values[at], values[at + 1], values[at + 2], values[at + 3],
                                    out var ex, out var ey, out var ez);
                                AsFbxAnimAddRotationKey(animContext, times[i], ex, ey, ez);
                                break;
                        }
                    }
                    AsFbxAnimEndKeyModify(animContext);
                    if (channel.Path == "rotation") AsFbxAnimApplyEulerFilter(animContext, 1e-5f);
                }
            }
        }
        finally
        {
            AsFbxAnimDisposeContext(ref animContext);
        }
    }

    private static float[] ReadFloats(GltfAccessorData data, int components, CancellationToken cancellationToken)
    {
        var expectedType = components switch { 1 => "SCALAR", 2 => "VEC2", 3 => "VEC3", 4 => "VEC4", 16 => "MAT4", _ => "" };
        if (!string.Equals(data.Type, expectedType, StringComparison.Ordinal) || data.ComponentType != 5126)
            throw new InvalidDataException("FBX accessor is not a supported float type.");
        var count = checked(data.Count * components);
        if (data.Source.Length != (long)count * 4)
            throw new InvalidDataException("FBX accessor length does not match its count/type.");
        var result = new float[count];
        using var stream = new SourceReadStream(data.Source, cancellationToken);
        var buffer = ArrayPool<byte>.Shared.Rent(1 << 16);
        try
        {
            var offset = 0;
            while (offset < result.Length)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var take = Math.Min(buffer.Length / 4, result.Length - offset);
                stream.ReadExactly(buffer.AsSpan(0, take * 4));
                for (var i = 0; i < take; i++)
                    result[offset + i] = BinaryPrimitives.ReadSingleLittleEndian(buffer.AsSpan(i * 4, 4));
                offset += take;
            }
            return result;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static void TransposeMatrices(float[] values)
    {
        if (values.Length % 16 != 0)
            throw new InvalidDataException("FBX inverse-bind data is not a whole number of matrices.");
        for (var i = 0; i < values.Length; i += 16)
        {
            for (var row = 0; row < 4; row++)
                for (var column = row + 1; column < 4; column++)
                    (values[i + column * 4 + row], values[i + row * 4 + column]) =
                        (values[i + row * 4 + column], values[i + column * 4 + row]);
        }
    }

    private static uint[] ReadUInts(GltfAccessorData data, int components, CancellationToken cancellationToken)
    {
        if ((components != 1 && components != 4) || (components == 1 && data.Type != "SCALAR") ||
            (components == 4 && data.Type != "VEC4"))
            throw new InvalidDataException("FBX accessor has an unsupported index type.");
        var count = checked(data.Count * components);
        var size = data.ComponentType switch { 5121 => 1, 5123 => 2, 5125 => 4, _ => 0 };
        if (size == 0 || data.Source.Length != (long)count * size)
            throw new InvalidDataException("FBX accessor length does not match its count/type.");
        var result = new uint[count];
        using var stream = new SourceReadStream(data.Source, cancellationToken);
        var buffer = ArrayPool<byte>.Shared.Rent(1 << 16);
        try
        {
            var offset = 0;
            while (offset < result.Length)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var take = Math.Min(buffer.Length / size, result.Length - offset);
                stream.ReadExactly(buffer.AsSpan(0, take * size));
                for (var i = 0; i < take; i++)
                {
                    var at = i * size;
                    result[offset + i] = size switch
                    {
                        1 => buffer[at],
                        2 => BinaryPrimitives.ReadUInt16LittleEndian(buffer.AsSpan(at, 2)),
                        _ => BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(at, 4)),
                    };
                }
                offset += take;
            }
            return result;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    // The audited AnimeStudio C ABI is UTF-8 and stdcall; every string parameter is explicitly
    // MarshalAs(LPUTF8Str), so the platform-default-string CA2101 warning is not applicable.
#pragma warning disable CA2101
    [DllImport(FbxNativeExporter.DllName, CallingConvention = CallingConvention.StdCall)]
    private static extern void AsUtilQuaternionToEuler(float qx, float qy, float qz, float qw,
        out float vx, out float vy, out float vz);

    [DllImport(FbxNativeExporter.DllName, CallingConvention = CallingConvention.StdCall)]
    private static extern IntPtr AsFbxCreateContext();

    [DllImport(FbxNativeExporter.DllName, CallingConvention = CallingConvention.StdCall)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AsFbxInitializeContext(IntPtr context, [MarshalAs(UnmanagedType.LPUTF8Str)] string fileName,
        float scaleFactor, int versionIndex, [MarshalAs(UnmanagedType.Bool)] bool isAscii,
        [MarshalAs(UnmanagedType.Bool)] bool is60Fps, out IntPtr errorMessage);

    [DllImport(FbxNativeExporter.DllName, CallingConvention = CallingConvention.StdCall)]
    private static extern void AsFbxDisposeContext(ref IntPtr context);

    [DllImport(FbxNativeExporter.DllName, CallingConvention = CallingConvention.StdCall)]
    private static extern IntPtr AsFbxGetSceneRootNode(IntPtr context);

    [DllImport(FbxNativeExporter.DllName, CallingConvention = CallingConvention.StdCall)]
    private static extern IntPtr AsFbxExportSingleFrame(IntPtr context, IntPtr parentNode,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string framePath, [MarshalAs(UnmanagedType.LPUTF8Str)] string frameName,
        float px, float py, float pz, float rx, float ry, float rz, float sx, float sy, float sz);

    [DllImport(FbxNativeExporter.DllName, CallingConvention = CallingConvention.StdCall)]
    private static extern void AsFbxSetJointsNode_CastToBone(IntPtr context, IntPtr node, float boneSize);

    [DllImport(FbxNativeExporter.DllName, CallingConvention = CallingConvention.StdCall)]
    private static extern void AsFbxSetJointsNode_Generic(IntPtr context, IntPtr node);

    [DllImport(FbxNativeExporter.DllName, CallingConvention = CallingConvention.StdCall)]
    private static extern void AsFbxPrepareMaterials(IntPtr context, int materialCount, int textureCount);

    [DllImport(FbxNativeExporter.DllName, CallingConvention = CallingConvention.StdCall)]
    private static extern IntPtr AsFbxCreateMaterial(IntPtr context, [MarshalAs(UnmanagedType.LPUTF8Str)] string name,
        float diffuseR, float diffuseG, float diffuseB, float ambientR, float ambientG, float ambientB,
        float emissiveR, float emissiveG, float emissiveB, float specularR, float specularG, float specularB,
        float reflectR, float reflectG, float reflectB, float shininess, float transparency);

    [DllImport(FbxNativeExporter.DllName, CallingConvention = CallingConvention.StdCall)]
    private static extern IntPtr AsFbxCreateTexture(IntPtr context, [MarshalAs(UnmanagedType.LPUTF8Str)] string name);

    [DllImport(FbxNativeExporter.DllName, CallingConvention = CallingConvention.StdCall)]
    private static extern void AsFbxLinkTexture(int dest, IntPtr texture, IntPtr material,
        float offsetX, float offsetY, float scaleX, float scaleY);

    [DllImport(FbxNativeExporter.DllName, CallingConvention = CallingConvention.StdCall)]
    private static extern int AsFbxAddMaterialToFrame(IntPtr frameNode, IntPtr material);

    [DllImport(FbxNativeExporter.DllName, CallingConvention = CallingConvention.StdCall)]
    private static extern void AsFbxSetFrameShadingModeToTextureShading(IntPtr frameNode);

    [DllImport(FbxNativeExporter.DllName, CallingConvention = CallingConvention.StdCall)]
    private static extern IntPtr AsFbxMeshCreateMesh(IntPtr context, IntPtr frameNode);

    [DllImport(FbxNativeExporter.DllName, CallingConvention = CallingConvention.StdCall)]
    private static extern void AsFbxMeshInitControlPoints(IntPtr mesh, int vertexCount);

    [DllImport(FbxNativeExporter.DllName, CallingConvention = CallingConvention.StdCall)]
    private static extern void AsFbxMeshCreateElementNormal(IntPtr mesh);

    [DllImport(FbxNativeExporter.DllName, CallingConvention = CallingConvention.StdCall)]
    private static extern void AsFbxMeshCreateUV(IntPtr mesh, int uv, int uvType);

    [DllImport(FbxNativeExporter.DllName, CallingConvention = CallingConvention.StdCall)]
    private static extern void AsFbxMeshCreateElementMaterial(IntPtr mesh);

    [DllImport(FbxNativeExporter.DllName, CallingConvention = CallingConvention.StdCall)]
    private static extern void AsFbxMeshSetControlPoint(IntPtr mesh, int index, float x, float y, float z);

    [DllImport(FbxNativeExporter.DllName, CallingConvention = CallingConvention.StdCall)]
    private static extern void AsFbxMeshElementNormalAdd(IntPtr mesh, int elementIndex, float x, float y, float z);

    [DllImport(FbxNativeExporter.DllName, CallingConvention = CallingConvention.StdCall)]
    private static extern void AsFbxMeshElementUVAdd(IntPtr mesh, int elementIndex, float u, float v);

    [DllImport(FbxNativeExporter.DllName, CallingConvention = CallingConvention.StdCall)]
    private static extern void AsFbxMeshAddPolygon(IntPtr mesh, int materialIndex, int i0, int i1, int i2);

    [DllImport(FbxNativeExporter.DllName, CallingConvention = CallingConvention.StdCall)]
    private static extern IntPtr AsFbxMeshCreateClusterArray(int boneCount);

    [DllImport(FbxNativeExporter.DllName, CallingConvention = CallingConvention.StdCall)]
    private static extern void AsFbxMeshDisposeClusterArray(ref IntPtr array);

    [DllImport(FbxNativeExporter.DllName, CallingConvention = CallingConvention.StdCall)]
    private static extern IntPtr AsFbxMeshCreateCluster(IntPtr context, IntPtr boneNode);

    [DllImport(FbxNativeExporter.DllName, CallingConvention = CallingConvention.StdCall)]
    private static extern void AsFbxMeshAddCluster(IntPtr array, IntPtr cluster);

    [DllImport(FbxNativeExporter.DllName, CallingConvention = CallingConvention.StdCall)]
    private static extern void AsFbxMeshSetBoneWeight(IntPtr array, int boneIndex, int vertexIndex, float weight);

    [DllImport(FbxNativeExporter.DllName, CallingConvention = CallingConvention.StdCall)]
    private static extern IntPtr AsFbxMeshCreateSkinContext(IntPtr context, IntPtr frameNode);

    [DllImport(FbxNativeExporter.DllName, CallingConvention = CallingConvention.StdCall)]
    private static extern void AsFbxMeshDisposeSkinContext(ref IntPtr skinContext);

    [DllImport(FbxNativeExporter.DllName, CallingConvention = CallingConvention.StdCall)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool FbxClusterArray_HasItemAt(IntPtr array, int index);

    [DllImport(FbxNativeExporter.DllName, CallingConvention = CallingConvention.StdCall)]
    private static extern unsafe void AsFbxMeshSkinAddCluster(IntPtr skinContext, IntPtr array, int index,
        float* boneMatrix);

    [DllImport(FbxNativeExporter.DllName, CallingConvention = CallingConvention.StdCall)]
    private static extern void AsFbxMeshAddDeformer(IntPtr skinContext, IntPtr mesh);

    [DllImport(FbxNativeExporter.DllName, CallingConvention = CallingConvention.StdCall)]
    private static extern IntPtr AsFbxAnimCreateContext([MarshalAs(UnmanagedType.Bool)] bool eulerFilter);

    [DllImport(FbxNativeExporter.DllName, CallingConvention = CallingConvention.StdCall)]
    private static extern void AsFbxAnimDisposeContext(ref IntPtr animContext);

    [DllImport(FbxNativeExporter.DllName, CallingConvention = CallingConvention.StdCall)]
    private static extern void AsFbxAnimPrepareStackAndLayer(IntPtr context, IntPtr animContext,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string takeName);

    [DllImport(FbxNativeExporter.DllName, CallingConvention = CallingConvention.StdCall)]
    private static extern void AsFbxAnimLoadCurves(IntPtr node, IntPtr animContext);

    [DllImport(FbxNativeExporter.DllName, CallingConvention = CallingConvention.StdCall)]
    private static extern void AsFbxAnimBeginKeyModify(IntPtr animContext);

    [DllImport(FbxNativeExporter.DllName, CallingConvention = CallingConvention.StdCall)]
    private static extern void AsFbxAnimEndKeyModify(IntPtr animContext);

    [DllImport(FbxNativeExporter.DllName, CallingConvention = CallingConvention.StdCall)]
    private static extern void AsFbxAnimAddScalingKey(IntPtr animContext, float time, float x, float y, float z);

    [DllImport(FbxNativeExporter.DllName, CallingConvention = CallingConvention.StdCall)]
    private static extern void AsFbxAnimAddRotationKey(IntPtr animContext, float time, float x, float y, float z);

    [DllImport(FbxNativeExporter.DllName, CallingConvention = CallingConvention.StdCall)]
    private static extern void AsFbxAnimAddTranslationKey(IntPtr animContext, float time, float x, float y, float z);

    [DllImport(FbxNativeExporter.DllName, CallingConvention = CallingConvention.StdCall)]
    private static extern void AsFbxAnimApplyEulerFilter(IntPtr animContext, float precision);

    [DllImport(FbxNativeExporter.DllName, CallingConvention = CallingConvention.StdCall)]
    private static extern void AsFbxExportScene(IntPtr context);
#pragma warning restore CA2101
}
