using System.Numerics;
using UnityAssetExplorer.Core.IO;

namespace UnityAssetExplorer.Core.Preview;

/// <summary>
/// UI-neutral static model pose. Positions/normals are already in glTF/world space so the viewer
/// only uploads buffers; skinning and node transforms never run on the UI thread.
/// </summary>
public sealed class ModelPreviewScene : IDisposable
{
    public ModelPreviewScene(IReadOnlyList<ModelPreviewNode> nodes, IReadOnlyList<ModelPreviewMesh> meshes,
        IReadOnlyList<ModelPreviewMaterial> materials, Vector3 min, Vector3 max)
    {
        Nodes = nodes;
        Meshes = meshes;
        Materials = materials;
        Min = min;
        Max = max;
    }

    public IReadOnlyList<ModelPreviewNode> Nodes { get; }
    public IReadOnlyList<ModelPreviewMesh> Meshes { get; }
    public IReadOnlyList<ModelPreviewMaterial> Materials { get; }
    public Vector3 Min { get; }
    public Vector3 Max { get; }
    public bool HasGeometry => Meshes.Count > 0 && Meshes.Any(static mesh => mesh.Primitives.Count > 0);
    public Vector3 Center => (Min + Max) * 0.5f;
    public float Radius => Math.Max(0.0001f, (Max - Min).Length() * 0.5f);

    public void Dispose()
    {
        foreach (var material in Materials) material.Dispose();
    }
}

public sealed record ModelPreviewNode(string Name, int Parent, Matrix4x4 World);

public sealed record ModelPreviewPrimitive(uint[] Indices, int Material);

public sealed class ModelPreviewMesh
{
    public ModelPreviewMesh(string name, float[] positions, float[]? normals, float[]? uvs,
        IReadOnlyList<ModelPreviewPrimitive> primitives)
    {
        Name = name;
        Positions = positions;
        Normals = normals;
        Uvs = uvs;
        Primitives = primitives;
    }

    public string Name { get; }
    /// <summary>XYZ triples in final world space.</summary>
    public float[] Positions { get; }
    /// <summary>XYZ triples, normalized, or null.</summary>
    public float[]? Normals { get; }
    /// <summary>UV pairs in glTF texture space.</summary>
    public float[]? Uvs { get; }
    public IReadOnlyList<ModelPreviewPrimitive> Primitives { get; }
}

public sealed class ModelPreviewMaterial : IDisposable
{
    public ModelPreviewMaterial(string name, float[] baseColor, bool doubleSided, string alphaMode,
        float alphaCutoff, byte[]? textureRgba, int textureWidth, int textureHeight,
        IRandomAccessSource? textureSource = null)
    {
        Name = name;
        BaseColor = baseColor;
        DoubleSided = doubleSided;
        AlphaMode = alphaMode;
        AlphaCutoff = alphaCutoff;
        TextureRgba = textureRgba;
        TextureWidth = textureWidth;
        TextureHeight = textureHeight;
        TextureSource = textureSource;
    }

    public string Name { get; }
    public float[] BaseColor { get; }
    public bool DoubleSided { get; }
    public string AlphaMode { get; }
    public float AlphaCutoff { get; }
    /// <summary>Top-down RGBA32 pixels, or null when the material has no usable base texture.</summary>
    public byte[]? TextureRgba { get; }
    /// <summary>Top-down RGBA32 VFS extent, or null when the texture is inlined or absent.</summary>
    public IRandomAccessSource? TextureSource { get; }
    public int TextureWidth { get; }
    public int TextureHeight { get; }

    public void Dispose()
    {
        TextureSource?.Dispose();
    }
}
